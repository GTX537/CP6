using CP6.Core.Services.Integration;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;
using static CP6.Core.Services.Plm.EngineeringQuoteStoreV1;

namespace CP6.Core.Services.Plm;

public sealed partial class EngineeringQuoteOwnerV1
{
    private static void ValidatePolicy(EngineeringQuotePolicyV1 policy)
    {
        if (policy.Product is not { Owner: BusinessOwner } || policy.Product.Id == Guid.Empty || !ValidDigest(policy.Product.Digest)
            || !ValidText(policy.LegalEntityKey, 64) || policy.ProductType is not ("SERVICE" or "PURCHASE_ONLY" or "CUSTOM_MAKE" or "STANDARD")
            || policy.ValidFrom == default || policy.ValidUntil <= policy.ValidFrom || policy.Mapping == null)
            throw Error("ENGINEERING_QUOTE_POLICY_INVALID", 400);
        Revision(policy.Product.Version);
        Reference(policy.Specification);
        if (policy.ProductType is "SERVICE" or "PURCHASE_ONLY")
        {
            if (policy.RequiredLoad != null || policy.Future != null) throw Error("ENGINEERING_QUOTE_POLICY_INVALID", 400);
            return;
        }
        if (policy.RequiredLoad is not { MinimumNewtons: > 0 } load || !ValidText(load.Method, 256) || !ValidText(load.Conditions, 2048))
            throw Error("ENGINEERING_QUOTE_LOAD_CRITERION_REQUIRED", 400);
        if (policy.Future is { } future && (future.RequiredBefore is not ("ORDER_CONFIRM" or "MANUFACTURING")
            || future.Kind is not ("APPLICABILITY" or "BEFORE_EXECUTION" or "CONTINUING_OBSERVATION")
            || !ValidText(future.ConditionId, 128) || future.ConditionId.Equals("LOAD_TEST", StringComparison.OrdinalIgnoreCase)
            || future.Owner != "ENG.REV" || !ValidText(future.Text, 2048, true)))
            throw Error("ENGINEERING_QUOTE_CONDITION_INVALID", 400);
    }

    private void ValidateSubject(EngineeringQuoteSubjectV1 subject, EngineeringQuotePolicyV1 policy)
    {
        if (subject == null || subject.TenantId != db.CurrentTenantId || subject.EnvironmentId != scope.EnvironmentId
            || subject.LegalEntityKey != policy.LegalEntityKey || subject.Product != policy.Product || subject.ProductType != policy.ProductType
            || subject.QuoteId == Guid.Empty || subject.LineId == Guid.Empty || !ValidText(subject.OfferKey, 256)
            || !ValidText(subject.CustomerKey, 256) || !ValidText(subject.Unit, 128) || subject.RequiredDate == default
            || subject.Quantity <= 0 || !ValidDigest(subject.BodyDigest) || !subject.HasEstimate && !policy.AllowsNoEstimate
            || subject.Mode != (policy.Future == null ? "STANDARD_FORMAL" : "CONDITIONAL_FORMAL"))
            throw Error("ENGINEERING_QUOTE_SUBJECT_MISMATCH");
    }

    private static void ValidAt(EngineeringQuotePolicyV1 policy, EngineeringQuoteFindingV1? finding, DateTimeOffset now)
    {
        if (now < policy.ValidFrom || now >= policy.ValidUntil || finding != null && now >= finding.ValidUntil
            || finding?.Load is { } load && (now < load.MeasuredAt || now >= load.ValidUntil))
            throw Error("ENGINEERING_QUOTE_OUTSIDE_VALIDITY", 412);
    }

    private async Task<string> Sources(OperationsAccessV1 access, EngineeringQuotePolicyV1 policy,
        EngineeringQuoteFindingV1? finding, bool current, CancellationToken ct)
    {
        ValidatePolicy(policy);
        if (finding != null) ValidateSubject(finding.Subject, policy);
        var engineering = await access.SourceAsync(OperationsOwnerV1.EngineeringProduct, ct);
        await engineering.RequireEngineeringProduct(policy.Specification.Id, ct);
        engineering.AtCommit(token => engineering.RequireEngineeringProduct(policy.Specification.Id, token));
        var mapping = await EngineeringProductMappingService.ReadUsageAsync(db, access, policy.Mapping, current, ct);
        if (mapping.ConfirmedLegalScope is not { } legal || legal.LegalEntity.Key != policy.LegalEntityKey
            || legal.IdentitySite.ProductRef != policy.Product || legal.IdentitySite.EngineeringRef != policy.Specification)
            throw Error("ENGINEERING_QUOTE_MAPPING_MISMATCH");
        var products = new EngineeringProductStoreV1(db);
        await products.Fence(false, ct);
        var specification = await products.Read(policy.Specification.Id, Revision(policy.Specification.Version), ct);
        if (specification.Reference != policy.Specification || !ValidText(specification.Product.Definition, 8000, true)
            || !ValidText(specification.Product.IdentificationSource, 8000, true)
            || current && (!specification.IsCurrent || specification.Product.Enabled != true))
            throw Error("ENGINEERING_QUOTE_SPECIFICATION_UNPROVEN");
        if (policy.ProductType is "SERVICE" or "PURCHASE_ONLY")
        {
            if (specification.Product.Category != policy.ProductType || mapping.ConfirmedTechnicalScope != null
                || finding != null && finding is not { ManufacturingApplicability: "NOT_APPLICABLE", Technical: null, Load: null })
                throw Error("ENGINEERING_QUOTE_APPLICABILITY_UNPROVEN");
            return finding == null ? "POLICY" : "NOT_APPLICABLE";
        }
        if (mapping.ConfirmedTechnicalScope is not { } technical || specification.Product.Category is "SERVICE" or "PURCHASE_ONLY")
            throw Error("ENGINEERING_QUOTE_TECHNICAL_SCOPE_REQUIRED");
        if (finding == null) return "POLICY";
        if (finding.ManufacturingApplicability != "APPLIES" || finding.Technical is not { } source
            || source.Baseline is not { Owner: EngineeringBaselineValuesV1.Owner } || source.Revision != technical.RevisionRef
            || source.Configuration != technical.ConfigurationRef || source.Candidate is not { Owner: IterationCandidateValuesV1.Owner }
            || source.RequirementSet is not { Owner: RequirementSetValuesV1.Owner })
            throw Error("ENGINEERING_QUOTE_TECHNICAL_SOURCE_REQUIRED");
        var baseline = await baselines.Source(access, source.Baseline, current, ct);
        var original = baseline.Original;
        var candidate = original.Review.Candidate;
        if (original.Revision.Reference != source.Revision || original.Command.Configuration != source.Configuration
            || original.Manifest.Digest != source.TechnicalManifestDigest || original.Review.Package.Digest != source.ReviewPackageDigest
            || original.Check.State != "PASS" || candidate.Reference != source.Candidate || candidate.Original.Definition.Product != policy.Specification
            || candidate.Original.Definition.Site != legal.IdentitySite.SiteRef || candidate.Original.Definition.RequirementSet != source.RequirementSet)
            throw Error("ENGINEERING_QUOTE_BASELINE_MISMATCH");
        var members = await sets.ReviewSource(await access.SourceAsync(OperationsOwnerV1.RequirementSet, ct), source.RequirementSet, current, ct);
        if (current && (!members.IsCurrent || members.State != "APPROVED" || members.Missing.Length != 0
            || members.MemberStatus is not { Length: > 0 } || members.MemberStatus.Any(member => !member.Requirement.IsCurrent || !member.Source.IsCurrent)))
            throw Error("ENGINEERING_QUOTE_REQUIREMENT_CHANGED", 412);
        var rule = policy.RequiredLoad!;
        if (finding.Load is not { } test || test.TestId == Guid.Empty || test.Method != rule.Method || test.Conditions != rule.Conditions
            || test.SustainedNewtons < 0 || !ValidText(test.Report, 8000, true) || test.MeasuredAt < original.FrozenAt
            || test.MeasuredAt < policy.ValidFrom || test.MeasuredAt >= test.ValidUntil)
            throw Error("ENGINEERING_QUOTE_LOAD_EVIDENCE_REQUIRED");
        return test.SustainedNewtons >= rule.MinimumNewtons ? "PASS" : "FAIL";
    }

    private async Task<EngineeringQuotePolicyV1> RequireRead(OperationsAccessV1 access, EngineeringQuoteStoreV1 store,
        EngineeringQuoteOriginalV1 original, CancellationToken ct)
    {
        var policy = original.Policy ?? (await store.Exact(original.Finding!.Policy, false, ct)).Policy
            ?? throw Error("OBJECT_FORBIDDEN", 404);
        await Sources(access, policy, original.Finding, false, ct);
        return policy;
    }
}
