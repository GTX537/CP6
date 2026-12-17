using System.Globalization;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.EstimateDraftRulesV2;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.Erp.EstimateVersionRulesV2;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;

namespace CP6.Core.Services.Erp;

internal sealed record EstimateFactFormatV2(Guid Id, string Revision, string Digest);
internal sealed record EstimateFactQuoteV2(Guid QuoteId, string QuoteKey, long VersionNo, string QuoteVersion, string Digest);
internal sealed record EstimateFactSubjectV2(Guid Tenant, string LegalEntityKey, string BaseCd, EstimateFactFormatV2 FormatRef,
    EstimateFactQuoteV2 QuoteRef, EstimatePriceSourceRefV2 SourceRelationRef, EstimatePriceSourceRefV2 SourceDetailRef,
    EstimateVersionRefV2 EstimateVersion);
internal sealed record EstimateFactRequestV2(string RequirementVersion, Guid GuardRequestId, string GuardRole,
    Guid ItemId, Guid BatchCommandKey, string FscIntentDigest, string SelectionDigest, string ActorPolicyRef,
    EstimateFactSubjectV2 Subject, long ExpectedEstimateControlRevision, string ExpectedEstimateSourceSetDigest,
    string CapturedFactDigest, string[] RequiredFieldPaths, EstimatePriceSourceRefV2 ExpectedQtnHead, string Purpose);
internal sealed record EstimateFactHeadsV2(EstimateVersionRefV2 Version, long ControlRevision, string SourceSetDigest);
internal sealed record EstimateFactResultV2(string Status, string Owner, EstimatePriceSourceRefV2 ContractBindingRef,
    Guid GuardRequestId, string GuardRole, string RequestDigest, EstimateFactSubjectV2 SubjectEcho,
    EstimateFactHeadsV2 CurrentHeads, string FactDigest, string[] AllowedFieldPaths, string FactKnowledge,
    string DecisionReason, EstimatePriceEvidenceRefV2 NativeEvidenceRef, bool HeldUntilTransactionEnd);

public sealed partial class EstimateSheetPriceOwnerV2
{
    private async Task RequireConsumerAction(OperationsAccessV1 access, string menu, string action, CancellationToken ct)
    {
        if (!access.OwnsContext(db) || db.Database.CurrentTransaction == null) throw Failure("OWNER_PARTICIPANT_UNPROVEN",503);
        async Task Check(CancellationToken token)
        {
            var actor = await PostgreSqlPermissionReader.ReadAsync(db,access.ActorId,token);
            if (!actor.ActionKeys.Contains(menu + ":" + action) || !await (from m in db.Sys_Menus.AsNoTracking()
                join a in db.Sys_MenuActions.AsNoTracking() on m.MenuId equals a.MenuId
                where m.MenuKey == menu && m.Enable && a.ActionCode == action select a.MenuId).AnyAsync(token))
                throw Missing();
        }
        await Check(ct);
        access.AtCommit(Check);
    }

    // 供报价 Owner 做准确 v2 解码。只读取测算档，不能凭投影写 Usage 或批准价格。
    internal async Task<EstimateBasisEvidenceV2> QuoteBasis(OperationsAccessV1 access, EstimateVersionRefV2 target, CancellationToken ct)
    {
        await RequireConsumerAction(access,"erp-quotation","edit",ct);
        var read = await RequireEstimateRead(access,ct);
        var (data,_,_) = await OpenVersion(access,read,target.EstimateId,target.VersionNo,ct);
        if (target != data.Version.Reference) throw Missing();
        var c = await versions.Control(target,ct);
        var v = data.Version;
        var source = new EstimatePriceSourceRefV2("Main.EST",target.EstimateId.ToString("D"),
            target.VersionNo.ToString(CultureInfo.InvariantCulture),target.Digest,"QUOTE_READ");
        var tiers = v.Result.Tiers.Select(x => new EstimateTierV2(x.Slot,x.Quantity,v.Result.OutputUnit,v.Result.Currency,
            x.SuggestedPrice,x.ProposedPrice,x.UnitCost)).ToArray();
        var projection = new { tenant = db.CurrentTenantId,source,target,c.ControlRevision,c.State,data.SourceSetDigest,
            v.AcknowledgedAssumptions,tiers,v.Model,v.Disclosure };
        var proof = new EstimatePriceEvidenceRefV2("Main.EST",source.Id,Digest("EST-QUOTE-PROJECTION-2",projection));
        return new(new(source,target,c.ControlRevision,c.State,data.SourceSetDigest,v.AcknowledgedAssumptions,tiers,proof),
            v.Model,v.Disclosure,v,versions.Protect(projection));
    }

    internal static string FactDigest(EstimateVersionContentV2 version,string[] paths)
    {
        if (paths == null || paths.Length == 0 || !paths.SequenceEqual(paths.Distinct().Order(StringComparer.Ordinal)))
            throw Invalid("EST_FACT_FIELDS_INVALID");
        var values = paths.Select(path => new
        {
            path, value = path switch
            {
                "body.title" => version.Body.Title,
                "body.productType" => version.Body.ProductType,
                "result.currency" => version.Result.Currency,
                "result.outputUnit" => version.Result.OutputUnit,
                "disclosure.digest" => version.Disclosure.Digest,
                _ => throw Invalid("EST_FACT_FIELDS_INVALID")
            }
        }).ToArray();
        return Digest("EST-FSC-FACTS-2",new { version.Reference,values });
    }

    // FSC 在自己真实的主事务中持有本守卫。报价关系及签发仍须另取 QTN_RELATION_FACT。
    internal async Task<EstimateFactResultV2> HoldEstimateFacts(OperationsAccessV1 access, EstimateFactRequestV2 request,
        CancellationToken ct)
    {
        if (!access.HoldsWriteFence) throw Failure("OWNER_PARTICIPANT_UNPROVEN",503);
        await RequireConsumerAction(access,"erp-fsc-checklist","issue",ct);
        var read = await RequireEstimateRead(access,ct);
        var r = OperationsOwnerV1.Freeze(request);
        if (r?.Subject?.EstimateVersion is not { } target || r.Subject.Tenant != db.CurrentTenantId) throw Missing();
        var subject = r.Subject;
        var (data,original,run) = await OpenVersion(access,read,target.EstimateId,target.VersionNo,ct);
        if (data.Version.Reference != target || original.LegalEntityKey != subject.LegalEntityKey ||
            original.BaseCd != subject.BaseCd) throw Missing();
        if (r.RequirementVersion != "ERPFSC-X1-R2-FG1" || r.GuardRole != "EST_FACT_READ" || r.GuardRequestId == Guid.Empty ||
            r.ItemId == Guid.Empty || r.BatchCommandKey == Guid.Empty || r.Purpose != "FSC_DOCUMENT_SNAPSHOT_READ" ||
            !SheetPriceProfileCatalogV1.Digest(r.FscIntentDigest) || !SheetPriceProfileCatalogV1.Digest(r.SelectionDigest) ||
            subject.FormatRef is not { } format || format.Id == Guid.Empty ||
            !SheetPriceProfileCatalogV1.Code(format.Revision,128) || !SheetPriceProfileCatalogV1.Digest(format.Digest) ||
            subject.QuoteRef is not { } quote || quote.QuoteId == Guid.Empty || quote.VersionNo is < 1 or > MaximumRevision ||
            !SheetPriceProfileCatalogV1.Code(quote.QuoteVersion,128) || !SheetPriceProfileCatalogV1.Code(quote.QuoteKey,128) ||
            !SheetPriceProfileCatalogV1.Digest(quote.Digest) || !Reference(subject.SourceRelationRef) ||
            !Reference(subject.SourceDetailRef) || !Reference(r.ExpectedQtnHead) || r.ActorPolicyRef != access.ReadScopeVersion)
            throw Invalid("EST_FACT_REQUEST_INVALID");
        var digest = FactDigest(data.Version,r.RequiredFieldPaths);
        if (r.CapturedFactDigest != digest || r.ExpectedEstimateSourceSetDigest != data.SourceSetDigest)
            throw Failure("EST_FACT_CHANGED");
        var guards = await GuardCalculationSources(access,FromRun(original,run),ct);
        await RequireMainClaim(access,original,true,ct);
        await prices.LockEstimateDraft(target.EstimateId,ct);
        var c = await versions.Control(target,ct);
        if (c.ControlRevision != r.ExpectedEstimateControlRevision || c.State != "AVAILABLE" ||
            Sources(run,guards) != data.SourceSetDigest) throw Failure("EST_FACT_CHANGED");
        var cut = await CaptureCalculationCut(db,ct);
        var requestDigest = Digest("ERPFSC_FACT_GUARD_REQUEST",new
        {
            r.RequirementVersion,r.GuardRequestId,r.GuardRole,r.ItemId,r.BatchCommandKey,r.FscIntentDigest,r.SelectionDigest,
            r.ActorPolicyRef,subject.Tenant,subject.LegalEntityKey,subject.BaseCd,subject.FormatRef,subject.QuoteRef,
            subject.SourceRelationRef,subject.SourceDetailRef,subject.EstimateVersion,r.ExpectedEstimateControlRevision,
            r.ExpectedEstimateSourceSetDigest,r.CapturedFactDigest,r.RequiredFieldPaths,r.ExpectedQtnHead,r.Purpose
        });
        var evidence = new EstimatePriceEvidenceRefV2("Main.EST",r.GuardRequestId.ToString("D"),
            Digest("EST-FSC-HELD-2",new { requestDigest,access.ActorId,cut,c,guards,digest }));
        var contract = new EstimatePriceSourceRefV2("Main.EST",r.RequirementVersion,"2",
            Digest("EST-FSC-BINDING-2",new { r.RequirementVersion,r.GuardRole,r.Purpose }),r.Purpose);
        return new("HELD","Main.EST",contract,r.GuardRequestId,r.GuardRole,requestDigest,subject,
            new(target,c.ControlRevision,data.SourceSetDigest),digest,r.RequiredFieldPaths,"KNOWN","EXACT",evidence,true);
    }
}
