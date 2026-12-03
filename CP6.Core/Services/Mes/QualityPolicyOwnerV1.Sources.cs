using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Mes;

public sealed partial class QualityPolicyOwnerV1
{
    public sealed record Option(string Schema,EngineeringSourceRefV1 Reference,QualitySourceOriginalV1 Original,EngineeringSourceRefV1? Control);
    public Task<Option[]> OptionsAsync(EngineeringSourceRefV1 specification,CancellationToken ct) => Run(false,async (a,store,t) =>
    {
        var proof = await specifications.Source(a,specification,null,false,t,fence.EnvironmentId.ToString("D"),runtime.EvidenceMode);
        var spec = JsonSerializer.Deserialize<QualitySpecificationBodyV1>(JsonDocumentBody(proof.OriginalSourceJson),EngineeringProductStoreV1.Json)
            ?? throw Error("QUALITY_SPEC_ORIGINAL_UNAVAILABLE",503);
        var result = new List<Option>();
        foreach (var row in await store.Options().Where(r => r.Active).ToArrayAsync(t))
        {
            var value = QualityPolicyStoreV1.Decode<QualitySourceOriginalV1>(row.Body,row.Digest);
            if (value.Product == spec.Product && value.Site == spec.Site && value.Stage == spec.Stage &&
                spec.Purposes.Contains(value.Purpose) && value.From <= clock.GetUtcNow() && clock.GetUtcNow() < value.Until &&
                value.AuthorizedScope is { } scope && scope.Product == value.Product && scope.Site == value.Site)
            {
                EngineeringSourceRefV1? control = null;
                if (row.SchemaName == "QAP-REQ-TECHNICAL-NA-1")
                {
                    var registered = naReaders.Where(x => x.AuthorityOwner == row.Issuer).Take(2).ToArray();
                    if (registered.Length != 1) continue;
                    var record = await registered[0].ReadAuthorizedAsync(db,a.ActorId,fence.EnvironmentId,runtime.EvidenceMode,
                        new(row.Issuer,row.Id,row.Version,row.Digest),false,t);
                    if (record == null || !record.Available || record.Mode != runtime.EvidenceMode || record.TenantId != db.CurrentTenantId ||
                        record.EnvironmentId != fence.EnvironmentId || record.AuthorityOwner != row.Issuer ||
                        record.Reference != new EngineeringSourceRefV1(row.Issuer,row.Id,row.Version,row.Digest) || Digest(record.Original) != Digest(value))
                        continue;
                    control = record.CurrentControl;
                }
                var units = await a.SourceAsync(OperationsOwnerV1.UomProfile,t);
                await units.RequireUomProfile(scope.PopulationUnit.Id,t);
                if (row.Issuer=="QUALITY") await ProfessionalDocuments(a,value,false,t);
                await ReadSourceEvidence(a,store,value,t);
                result.Add(new(row.SchemaName,new(row.Issuer,row.Id,row.Version,row.Digest),value,control));
            }
        }
        return result.ToArray();
    },ct);
    private async Task<QualitySourceOriginalV1> Original(QualityPolicyStoreV1 store, EngineeringSourceRefV1? reference,
        string schema, QualityPolicyScopeV1 scope, string missing, CancellationToken ct)
    {
        if (reference == null || reference.Id == Guid.Empty || !EngineeringProductValuesV1.ValidDigest(reference.Digest))
            throw Error(missing);
        var row = await store.Source(reference, ct);
        if (row == null || !row.Active || row.SchemaName != schema || row.Version != reference.Version || row.Digest != reference.Digest)
            throw Error(missing);
        var value = QualityPolicyStoreV1.Decode<QualitySourceOriginalV1>(row.Body,row.Digest);
        var now = clock.GetUtcNow();
        if (value.Product != scope.Product || value.Site != scope.Site || value.Stage != scope.Stage ||
            value.SourceKind != scope.SourceKind || value.Purpose != scope.Purpose || now < value.From || now >= value.Until ||
            scope.From < value.From || scope.Until > value.Until || !ValidEvidence(value.ScopeAuthority) ||
            !ValidEvidence(value.Reason) || value.OriginalRecords is not { Length: > 0 } || value.OriginalRecords.Any(r => !ValidEvidence(r)))
            throw Error(missing);
        return value;
    }

    private static bool ValidEvidence(EngineeringSourceRefV1? reference) => Evidence(reference);

    private async Task ProfessionalDocuments(OperationsAccessV1 access,QualitySourceOriginalV1 terms,bool qualified,CancellationToken ct)
    {
        if (terms.OriginalRecords is not {Length:>0}) throw Hidden();
        foreach (var documentRef in terms.OriginalRecords.Distinct())
        {
            if (documentRef.Owner==QualitySpecificationValuesV1.Owner)
            {
                await specifications.Source(access,documentRef,terms.Product,qualified,ct,fence.EnvironmentId.ToString("D"),
                    runtime.EvidenceMode,terms.Site,terms.Stage);
                continue;
            }
            if (documentRef.Owner!=ControlledDocumentValuesV1.Owner)
                throw qualified ? Error("PROFESSIONAL_BASIS_MISSING") : Hidden();
            var documentAccess=await access.SourceAsync(OperationsOwnerV1.ControlledDocument,ct);
            var doc=await documents.ReviewSource(documentAccess,documentRef,qualified,ct,fence.EnvironmentId.ToString("D"));
            if (doc.Body.ProductRef!=terms.Product || qualified && (!doc.IsCurrent || doc.State!="APPROVED"))
                throw qualified ? Error("PROFESSIONAL_BASIS_MISSING") : Hidden();
        }
    }

    private async Task ReadProfessionalTerms(OperationsAccessV1 access,QualityPolicyStoreV1 store,QualityPolicyInputV1 input,CancellationToken ct)
    {
        if (input.ProfessionalTerms is { } r)
        {
            if (r.Owner!="QUALITY" || !ValidEvidence(r)) throw Hidden();
            var bytes=await store.ExactSource(r,ct) ?? throw Hidden();
            var terms=QualityPolicyStoreV1.Decode<QualitySourceOriginalV1>(bytes,r.Digest);
            await ProfessionalDocuments(access,terms,false,ct);
            store.ReadableEvidence.UnionWith(terms.OriginalRecords);
            await ReadSourceEvidence(access,store,terms,ct);
        }
        await ReadEvidence(access,store,RuleEvidence(input.Characteristics,input.Decisions),ct);
    }

    private async Task<QualityRequirementV1[]> Requirements(OperationsAccessV1 access, QualityPolicyStoreV1 store,
        QualityTechnicalBindingV1 binding, bool qualified, CancellationToken ct)
    {
        var s = binding.Scope;
        if (qualified && !ValidEvidence(s.Supplier ?? s.SupplierNotApplicable)) throw Error("SUPPLIER_SCOPE_UNPROVEN");
        var proof = await specifications.Source(access,binding.Specification,s.Product,qualified,ct,
            fence.EnvironmentId.ToString("D"),runtime.EvidenceMode,s.Site,s.Stage);
        var body = JsonSerializer.Deserialize<QualitySpecificationBodyV1>(
            JsonDocumentBody(proof.OriginalSourceJson), EngineeringProductStoreV1.Json) ?? throw Error("QUALITY_SPEC_ORIGINAL_UNAVAILABLE",503);
        if (body.Product != s.Product || body.Site != s.Site || body.Stage != s.Stage || !body.Purposes.Contains(s.Purpose))
            throw Error("QUALITY_REQUIREMENT_SCOPE_MISMATCH");
        store.ReadableEvidence.Add(binding.Specification);
        store.ReadableEvidence.Add(new(s.Product.Owner,s.Product.Id,s.Product.Version,s.Product.Digest));
        store.ReadableEvidence.Add(s.Site);
        store.ReadableEvidence.UnionWith(QualitySpecificationValuesV1.Documents(body));
        if (qualified && (proof.Control != binding.SpecificationControl || proof.Availability != "AVAILABLE" || proof.Approval == null))
            throw Error("QUALITY_REQUIREMENTS_INCOMPLETE");
        var requirements = proof.Requirements.ToDictionary(r => r.Id,StringComparer.Ordinal);
        var unitAccess = await access.SourceAsync(OperationsOwnerV1.UomProfile,ct);
        var unit = await UomProfileOwnerV1.ReadOwnedAsync(db,unitAccess,s.PopulationUnit.Id,
            EngineeringProductValuesV1.Revision(s.PopulationUnit.Version),ct);
        if (unit.Reference != s.PopulationUnit || qualified && (!unit.IsCurrent || unit.Profile.Enabled != true))
            throw Error("UNIT_SOURCE_CHANGED",412);
        store.ReadableEvidence.Add(new(unit.Reference.Owner,unit.Reference.Id,unit.Reference.Version,unit.Reference.Digest));
        if (binding.Baseline != null)
        {
            var frozen = await baselines.Source(access,binding.Baseline,qualified,ct);
            if (frozen.Original.Check.Input.ProductRef != s.Product) throw Error("TECHNICAL_BINDING_MISMATCH");
            if (s.Configuration != null && s.Configuration != new EngineeringSourceRefV1(frozen.Original.Command.Configuration.Owner,
                frozen.Original.Command.Configuration.Id,frozen.Original.Command.Configuration.Version,frozen.Original.Command.Configuration.Digest))
                throw Error("TECHNICAL_BINDING_MISMATCH");
            store.ReadableEvidence.Add(frozen.Reference);
            if (s.Configuration != null) store.ReadableEvidence.Add(s.Configuration);
            foreach (var pin in frozen.Original.Check.Sources.Where(p => p.NativeSchema == "cp6_quality_specification_v1").DistinctBy(p => p.Reference))
            {
                var member = await specifications.Source(access,pin.Reference,s.Product,qualified,ct);
                if (member.OriginalSourceJson != pin.OriginalJson) throw Error("TECHNICAL_MEMBER_CHANGED",412);
                var professional = JsonSerializer.Deserialize<QualitySpecificationBodyV1>(JsonDocumentBody(member.OriginalSourceJson),
                    EngineeringProductStoreV1.Json) ?? throw Error("QUALITY_SPEC_ORIGINAL_UNAVAILABLE",503);
                if (professional.Site != s.Site || professional.Stage != s.Stage || !professional.Purposes.Contains(s.Purpose)) continue;
                foreach (var requirement in member.Requirements)
                {
                    if (requirements.TryGetValue(requirement.Id,out var existing) && Digest(existing) != Digest(requirement))
                        throw Error("QUALITY_REQUIREMENT_CONFLICT");
                    requirements[requirement.Id] = requirement;
                }
            }
        }
        else if (binding.TechnicalNa != null || qualified)
        {
            var r = binding.TechnicalNa;
            if (r?.Owner is not ("MASTER" or "ENG") || !ValidEvidence(r)) throw Error("TECHNICAL_NA_UNPROVEN");
            var readers = naReaders.Where(p => p.AuthorityOwner == r.Owner).Take(2).ToArray();
            if (readers.Length != 1) throw qualified ? Error("TECHNICAL_NA_AUTHORITY_UNREGISTERED") : Hidden();
            async Task<QualitySourceOriginalV1> Check(CancellationToken token)
            {
                var proof = await readers[0].ReadAuthorizedAsync(db,access.ActorId,fence.EnvironmentId,runtime.EvidenceMode,r,qualified,token);
                if (proof == null) throw qualified ? Error("TECHNICAL_NA_UNPROVEN") : Hidden();
                var v = proof.Original;
                if (proof.Reference != r || proof.AuthorityOwner != r.Owner || proof.TenantId != db.CurrentTenantId ||
                    proof.EnvironmentId != fence.EnvironmentId || proof.Mode != runtime.EvidenceMode || !ValidEvidence(proof.CurrentControl) ||
                    proof.CurrentControl.Owner != r.Owner || v.Product != s.Product || v.Site != s.Site || v.Stage != s.Stage ||
                    v.SourceKind != s.SourceKind || v.Purpose != s.Purpose || !ValidEvidence(v.ScopeAuthority) || !ValidEvidence(v.Reason) ||
                    v.OriginalRecords is not {Length:>0} || v.OriginalRecords.Any(x => !ValidEvidence(x)) ||
                    s.Configuration != null || v.AuthorizedScope != null && Digest(v.AuthorizedScope) != Digest(s))
                    throw Error("TECHNICAL_BINDING_MISMATCH");
                if (qualified && (!proof.Available || proof.CurrentControl != binding.TechnicalNaControl ||
                    clock.GetUtcNow() < v.From || clock.GetUtcNow() >= v.Until || s.From < v.From || s.Until > v.Until))
                    throw Error("TECHNICAL_NA_UNPROVEN");
                return v;
            }
            var original = await Check(ct);
            await ReadSourceEvidence(access,store,original,ct);
            if (qualified) access.AtCommit(Check);
        }
        if (binding.DispatchId is { } dispatch)
        {
            var relAccess = await access.SourceAsync(ReleaseUsePolicy.Resource,ct);
            var reader = await owner.AuthorityAsync(ReleaseUsePolicy.Resource,"query",ct);
            // REL 的原协议从首个 authority 取得读者；独立参加者使用 REL 读权，最终检查归外层。
            var participant = new OperationsAccessV1(db,owner,reader);
            CP6.Entity.DomainModels.Plm.ReleaseUseView value;
            try { value=await releases.ReservationSource(db,participant,dispatch,qualified,ct); }
            catch (OrderPriceCorrectionException error) when (qualified && error.Status==409)
            { throw Error("PURPOSE_UNPROVEN"); }
            access.AtCommit(t => owner.ValidateFinalAuthorityAsync(participant,relAccess.ActorId,t));
            if (qualified)
            {
                var rel = value.Snapshot;
                if (value.Authorization != binding.UseAuthorization || rel == null || binding.Baseline == null ||
                    rel.Scope.Site != AsRelease(s.Site) || rel.Scope.Baseline != AsRelease(binding.Baseline) ||
                    rel.Scope.Purpose != s.Purpose || s.Operation is { } op && !ReleaseUsePolicy.Limits(rel.Scope).Any(l => l.OccurrenceId == op))
                    throw Error("PURPOSE_UNPROVEN");
                access.AtCommit(async t =>
                {
                    releases.RequireReservationWindow(rel.Scope);
                    await releases.RequireReservationHead(dispatch,value.Authorization!,t);
                });
            }
        }
        await ReadEvidence(access,store,ScopeEvidence(s),ct);
        return requirements.Values.OrderBy(r => r.Id,StringComparer.Ordinal).ToArray();
    }

    private static CP6.Entity.DomainModels.Plm.ReleaseUseRef AsRelease(EngineeringSourceRefV1 r) => new(r.Owner,r.Id,r.Version,r.Digest);

    private static JsonElement JsonDocumentBody(string? original)
    {
        if (original == null) throw Error("QUALITY_SPEC_ORIGINAL_UNAVAILABLE",503);
        using var document = JsonDocument.Parse(original);
        return document.RootElement.GetProperty("body").Clone();
    }

    private async Task Qualify(OperationsAccessV1 access, QualityPolicyStoreV1 store, string kind, QualityPolicyInputV1 input,
        CancellationToken ct)
    {
        foreach (var binding in input.Bindings)
        {
            var requirements = await Requirements(access,store,binding,true,ct);
            if (kind == "POLICY") continue;
            var schema = kind == "GROUND" ? "QAP-GROUND-BASIS-1" : "QAP-STANDARD-1";
            if (input.ProfessionalTerms?.Owner != "QUALITY") throw Error("PROFESSIONAL_BASIS_MISSING");
            var terms = await Original(store,input.ProfessionalTerms,schema,binding.Scope,"PROFESSIONAL_BASIS_MISSING",ct);
            await ProfessionalDocuments(access,terms,true,ct);
            access.AtCommit(t => Original(store,input.ProfessionalTerms,schema,binding.Scope,"PROFESSIONAL_BASIS_MISSING",t));
            if (terms.AuthorizedScope == null || Digest(terms.AuthorizedScope) != Digest(binding.Scope)) throw Error("PROFESSIONAL_SCOPE_MISMATCH");
            if (kind == "GROUND")
            {
                if (input.Decisions == null || terms.Decisions == null || Digest(terms.Decisions) != Digest(input.Decisions))
                    throw Error("GROUND_BASIS_MISSING");
                ValidateGround(input.Mode,requirements,input.Decisions,terms.BudgetKind);
            }
            else
            {
                if (input.Characteristics == null || terms.Characteristics == null) throw Error("PLAN_MISSING");
                ValidatePlan(binding.Scope,requirements,input.Characteristics,terms.Characteristics);
            }
        }
        if (kind != "POLICY") return;
        var reference = input.Mode == "REQUIRED" ? input.Plan : input.Ground;
        if (reference == null) throw Error(input.Mode == "REQUIRED" ? "PLAN_MISSING" : "GROUND_MISSING");
        var approved = await Linked(access,store,reference,input.Mode == "REQUIRED" ? "PLAN" : "GROUND",ct);
        if (approved.Original.Input.Mode != input.Mode || input.Bindings.Any(b =>
            !approved.Original.Input.Bindings.Any(p => Digest(p) == Digest(b)))) throw Error("POLICY_SCOPE_MISMATCH");
        await Qualify(access,store,approved.Original.Kind,approved.Original.Input,ct);
    }
}
