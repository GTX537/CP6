using CP6.Core.Services.Erp;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

internal static class ConfigurationSubstitutionValuesV1
{
    internal static void Publication(SubstitutionPublicationV1? command)
    {
        if (command is null || command.OperationId == Guid.Empty || command.Rules is null || command.Rules.Length > 128)
            throw Invalid();
        ConfigurationRuleValuesV1.Ref(command.Configuration);
        EngineeringRoutingValuesV1.Text(command.Reason);
        if (command.ExpectedTag != ConfigurationSubstitutionStoreV1.Absent &&
            (command.ExpectedTag is not { Length: 108 } || !command.ExpectedTag.StartsWith("\"CFG1:", StringComparison.Ordinal)
                || command.ExpectedTag[42] != ':' || command.ExpectedTag[^1] != '"' ||
                !Guid.TryParseExact(command.ExpectedTag.AsSpan(6, 36), "D", out var taggedRoot) ||
                !ValidDigest(command.ExpectedTag[43..^1]) ||
                command.ExpectedTag != ConfigurationSubstitutionStoreV1.Tag(taggedRoot, command.ExpectedTag[43..^1])))
            throw Invalid();

        var ids = new HashSet<Guid>();
        foreach (var rule in command.Rules)
        {
            if (rule is null || rule.Id == Guid.Empty || !ids.Add(rule.Id) || rule.BasisApproval == Guid.Empty ||
                rule.Disposition is not ("ALTERNATIVE" or "MANDATORY" or "PROHIBITED") ||
                rule.Rounding is not ("EXACT" or "CEILING") || rule.Provided is not { Length: >= 1 and <= 100 })
                throw Invalid();
            Demand(rule.Required);
            EngineeringBomValuesV1.Ref(rule.BasisBom);
            Scope(rule.Scope);
            foreach (var member in rule.Provided) Material(member);
            if (rule.Provided.Select(member => member.Item.Id).Distinct().Count() != rule.Provided.Length ||
                rule.Provided.Any(member => SameItemIdentity(member, rule.Required.Material)))
                throw Invalid();
        }
    }

    internal static void Resolve(SubstitutionResolveV1? query)
    {
        if (query is null || query.OperationId == Guid.Empty || query.Available?.Length > 128 || query.Options is null)
            throw Invalid();
        ConfigurationRuleValuesV1.Ref(query.Configuration);
        Demand(query.Required);
        References(query.Site, query.Customer);
        Activity(query.Activity);
        ConfigurationRuleValuesV1.Options(query.Options);
        EngineeringBomValuesV1.MaterialTime(query.At);
        if (UomProfileValuesV1.NonNegativeQuantityUnits(query.RequiredQuantity, UomProfileValuesV1.MaxDigits).Sign == 0)
            throw Invalid();
        if (query.Choice is { } choice)
        {
            if (choice.RuleId == Guid.Empty || choice.Catalogue is not { Owner: ConfigurationSubstitutionStoreV1.Owner } reference ||
                reference.Id == Guid.Empty || !ValidDigest(reference.Digest)) throw Invalid();
            Revision(reference.Version);
        }

        var seen = new HashSet<(string Owner, Guid Id)>();
        foreach (var member in query.Available ?? [])
        {
            if (member is null) throw Invalid();
            Material(member.Material);
            if (!seen.Add((member.Material.Item.Owner, member.Material.Item.Id))) throw Invalid();
            UomProfileValuesV1.NonNegativeQuantityUnits(member.Quantity, UomProfileValuesV1.MaxDigits);
        }
    }

    private static bool SameItemIdentity(SubstitutionMaterialV1 a, SubstitutionMaterialV1 b) =>
        a.Item.Owner == b.Item.Owner && a.Item.Id == b.Item.Id;

    private static void Material(SubstitutionMaterialV1? material)
    {
        if (material is null) throw Invalid();
        EngineeringBomValuesV1.Item(material.Item);
        UomProfileValuesV1.Reference(material.Unit);
    }

    private static void Demand(SubstitutionDemandV1? required)
    {
        if (required is null || required.OccurrenceId == Guid.Empty) throw Invalid();
        EngineeringBomValuesV1.Ref(required.Bom);
        Material(required.Material);
    }

    private static void Scope(SubstitutionScopeV1? scope)
    {
        if (scope is null || scope.Options is null ||
            EngineeringBomValuesV1.MaterialTime(scope.ValidFrom) >= EngineeringBomValuesV1.MaterialTime(scope.ValidTo))
            throw Invalid();
        References(scope.Site, scope.Customer);
        Activity(scope.Activity);
        ConfigurationRuleValuesV1.Options(scope.Options);
    }

    private static void References(EngineeringSourceRefV1? site, BusinessPartnerIdentityRefV1? customer)
    {
        if (site is not { Owner: SiteOwner } || site.Id == Guid.Empty || !ValidDigest(site.Digest) ||
            customer is not { Owner: BusinessPartnerIdentityOwnerV1.Owner } || customer.Id == Guid.Empty || !ValidDigest(customer.Digest))
            throw Invalid();
        Revision(site.Version);
        Revision(customer.Version);
    }

    private static void Activity(string activity)
    {
        if (activity is not ("MANUFACTURE" or "PROCURE" or "SHIP" or "SERVICE"))
            throw Invalid();
    }

    internal static OrderPriceCorrectionException Invalid() => Error("CFG_SUBSTITUTION_INPUT_INVALID", 400);
}
