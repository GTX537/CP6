using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;

namespace CP6.Core.Services.Mes;

public sealed partial class QualityPolicyOwnerV1
{
    private static bool OriginalNotVisible(OrderPriceCorrectionException e) =>
        e.Status is 403 or 404 or 412 || e.Message=="PHYSICAL_SITE_UNAVAILABLE";

    private static IEnumerable<EngineeringSourceRefV1?> RuleEvidence(QualityCharacteristicV1[]? rules,
        QualityGroundDecisionV1[]? decisions) =>
        (rules ?? []).SelectMany(r => new[] { r.StandardDocument,r.PointTemplate,r.SamplingTable,r.Homogeneity,r.Method })
            .Concat((decisions ?? []).SelectMany(d => new[] { d.Basis,d.WaiverAuthority }));

    private static IEnumerable<EngineeringSourceRefV1?> ScopeEvidence(QualityPolicyScopeV1 scope) =>
        (scope.Domains ?? []).Select(d => d.Domain).Cast<EngineeringSourceRefV1?>()
            .Append(scope.Supplier).Append(scope.SupplierNotApplicable).Append(scope.Configuration);

    private Task ReadSourceEvidence(OperationsAccessV1 reader, QualityPolicyStoreV1 store, QualitySourceOriginalV1 source,
        CancellationToken ct)
    {
        var references = RuleEvidence(source.Characteristics,source.Decisions).Concat(source.OriginalRecords)
            .Append(source.Reason).Append(source.ScopeAuthority).Append(source.Site)
            .Append(new(source.Product.Owner,source.Product.Id,source.Product.Version,source.Product.Digest));
        if (source.AuthorizedScope is { } scope)
            references = references.Concat(ScopeEvidence(scope)).Append(scope.Site)
                .Append(new(scope.Product.Owner,scope.Product.Id,scope.Product.Version,scope.Product.Digest))
                .Append(new(scope.PopulationUnit.Owner,scope.PopulationUnit.Id,
                scope.PopulationUnit.Version,scope.PopulationUnit.Digest));
        return ReadEvidence(reader,store,references,ct);
    }

    private Task ReadPopulationEvidence(OperationsAccessV1 reader, QualityPolicyStoreV1 store, EngineeringSourceRefV1 domain,
        EngineeringSourceRefV1? lot, EngineeringSourceRefV1 memberSet, QualityMemberV1[] members, CancellationToken ct) =>
        ReadEvidence(reader,store,new[] { domain,lot,memberSet }.Concat(members.Select(m => m.Evidence)),ct);

    private Task ReadSamplingEvidence(OperationsAccessV1 reader, QualityPolicyStoreV1 store,
        QualityPolicyResolutionV1 result, CancellationToken ct)
    {
        var evidence = RuleEvidence(result.Instructions,null)
            .Concat((result.Sampling ?? []).SelectMany(sample => sample.Members.Select(m => m.Evidence)
                .Append(sample.MemberSet).Append(sample.PointTemplate)));
        return ReadEvidence(reader,store,evidence,ct);
    }

    private async Task ReadEvidence(OperationsAccessV1 reader, QualityPolicyStoreV1 store,
        IEnumerable<EngineeringSourceRefV1?> references, CancellationToken ct)
    {
        foreach (var reference in references.OfType<EngineeringSourceRefV1>().Distinct())
        {
            if (store.ReadableEvidence.Contains(reference)) continue;
            if (!ValidEvidence(reference)) throw Hidden();
            try { await ReadEvidenceOriginal(reader,reference,ct); }
            catch (OrderPriceCorrectionException e) when (e.Status is 400 or 403 or 404 or 412 || e.Message == "PHYSICAL_SITE_UNAVAILABLE")
            { throw Hidden(); }
            store.ReadableEvidence.Add(reference);
        }
    }

    private async Task ReadEvidenceOriginal(OperationsAccessV1 access, EngineeringSourceRefV1 r, CancellationToken ct)
    {
        long Revision() => EngineeringProductValuesV1.Revision(r.Version);
        Task<OperationsAccessV1> Reader(string resource) => access.SourceAsync(resource,ct);
        switch (r.Owner)
        {
            case IqcQualityNoticeV1.Owner:
                if (runtime.EvidenceMode != "REAL" ||
                    resultReaders.OfType<IqcQualityResultReaderV1>().SingleOrDefault() is not { } iqc ||
                    !await iqc.ReadDecision(access, fence.EnvironmentId, r, ct)) throw Hidden();
                return;
            case ControlledDocumentValuesV1.Owner:
                await documents.ReviewSource(await Reader(OperationsOwnerV1.ControlledDocument),r,false,ct,fence.EnvironmentId.ToString("D"));
                return;
            case QualitySpecificationValuesV1.Owner:
                await specifications.Source(access,r,null,false,ct,fence.EnvironmentId.ToString("D"),runtime.EvidenceMode);
                return;
            case EngineeringProductValuesV1.BusinessOwner:
                var business = await CommercialProductIdentityReader.ReadOwnedAsync(db,await Reader(OperationsOwnerV1.Product),r.Id,Revision(),ct);
                if (business.Reference != r) throw Hidden();
                return;
            case EngineeringProductValuesV1.MappingOwner:
                await EngineeringProductMappingService.ReadUsageAsync(db,access,new(r.Owner,r.Id,r.Version,r.Digest),false,ct);
                return;
            case EngineeringProductValuesV1.Owner:
                var product = await EngineeringProductOwnerV1.ReadOwnedAsync(db,await Reader(OperationsOwnerV1.EngineeringProduct),r.Id,Revision(),ct);
                if (product.Reference != new EngineeringProductRefV1(r.Owner,r.Id,r.Version,r.Digest)) throw Hidden();
                return;
            case EngineeringProductValuesV1.SiteOwner:
                var site = await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db,await Reader(OperationsOwnerV1.PhysicalSite),r.Id,ct,Revision());
                if (site.Reference != r) throw Hidden();
                return;
            case UomProfileValuesV1.Owner:
                var unit = await UomProfileOwnerV1.ReadOwnedAsync(db,await Reader(OperationsOwnerV1.UomProfile),r.Id,Revision(),ct);
                if (unit.Reference != new UomProfileRefV1(r.Owner,r.Id,r.Version,r.Digest)) throw Hidden();
                return;
            case BusinessPartnerIdentityOwnerV1.Owner:
                var partner = await BusinessPartnerIdentityOwnerV1.ReadOwnedAsync(db,await Reader(OperationsOwnerV1.BusinessPartner),r.Id,Revision(),ct);
                if (partner.Reference != new BusinessPartnerIdentityRefV1(r.Owner,r.Id,r.Version,r.Digest)) throw Hidden();
                return;
            case EngineeringBaselineValuesV1.Owner:
                await baselines.Source(access,r,false,ct);
                return;
            case ConfigurationRuleValuesV1.Owner:
                await new ConfigurationRuleOwnerV1(db,owner).Source(access,r,null,false,ct);
                return;
            default:
                var readers = evidenceReaders.Where(p => p.SourceOwner == r.Owner).Take(2).ToArray();
                if (readers.Length != 1) throw Hidden();
                async Task Check(CancellationToken token)
                {
                    if (!await readers[0].CanReadOriginalAsync(db,access.ActorId,fence.EnvironmentId,runtime.EvidenceMode,r,token))
                        throw Hidden();
                }
                await Check(ct);
                access.AtCommit(Check);
                return;
        }
    }
}
