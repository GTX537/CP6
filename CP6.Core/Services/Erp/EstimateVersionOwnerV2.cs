using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using static CP6.Core.Services.Erp.EstimateDraftRulesV2;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.Erp.EstimateVersionRulesV2;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

public sealed partial class EstimateSheetPriceOwnerV2
{
    private const string VersionOwner = "Main.Erp.EstimateVersion.v2";
    private readonly EstimateVersionStoreV2 versions = new(db, protection);

    public Task<EstimatePreviewV2> PreviewSealAsync(Guid id, EstimateSealPreviewV2 request, CancellationToken ct = default) =>
        Retry(() => DraftAccess<EstimatePreviewV2>(true, async (access, read, token) =>
        {
            var draft = await ManageVersion(access,read,id,token);
            if (request?.Run is null || !SheetPriceProfileCatalogV1.Code(request.PurposeNote,1000))
                throw Failure("EST_SEAL_INPUT_INVALID",400);
            var run = await LoadCalculationRun(access,read,id,request.Run.RunId,token);
            RequireCurrentRun(draft,run,request.Run,request.ExpectedDraftRevision);
            var disclosure = Disclosure(run);
            var plan = new EstimateSealPlanV2(db.CurrentTenantId,access.ActorId,draft.LegalEntityKey,draft.BaseCd,
                Guid.NewGuid(),id,draft.DraftRevision,run.Reference,request.PurposeNote,Now(clock).AddMinutes(10),
                run.Result.Model,disclosure,run.Result.AssumptionBindings.OrderBy(x => x.BindingId).ToArray(),Sources(run,run.Guards));
            var digest = CommercialCanonicalV1.Digest("EST-SEAL-PLAN-2",plan);
            await versions.Plan(plan,digest,token);
            return new(new(plan.PlanId,digest,plan.ExpiresAt),id,plan.Revision,run.Reference,true,[],plan.Assumptions,plan.Model,disclosure);
        },ct),ct);

    private static void RequireCurrentRun(EstimateFullDraftV2 draft, EstimateCalculationRunV2 run,
        EstimateCalculationRunRefV2 reference, long revision)
    {
        var current = new EstimateCalculationInputV2(draft);
        if (run.Reference != reference || run.DraftRevision != revision || draft.DraftRevision != revision ||
            current.Head.InputDigest != reference.InputDigest || current.Head.Model != run.Result.Model ||
            !CommercialCanonicalV1.Data(current.Bindings).AsSpan().SequenceEqual(CommercialCanonicalV1.Data(run.Bindings)))
            throw Failure("RUN_NOT_CURRENT",412);
    }

    private async Task<EstimateFullDraftV2> ManageVersion(OperationsAccessV1 access, OperationsAccessV1 read, Guid id, CancellationToken ct)
    {
        var (row,draft) = await ReadFull(access,read,id,null,ct);
        var write = await access.ActionAsync(Resource,"edit",ct);
        if (!await write.CanAccessEstimateDraft(row.Creator,row.DepartmentId,ct)) throw Missing();
        write.RequireAmountWrite();
        write.RequirePriceWrite();
        await prices.RequireEstimateBase(access,draft.LegalEntityKey,draft.BaseCd,manage:true,ct);
        return draft;
    }

    public Task<EstimateVersionDecisionV2> SealAsync(Guid id, Guid key, string? etag, EstimateSealV2 request,
        CancellationToken ct = default) =>
        VersionCommand(id,key,etag,"SEAL",null,request,async (access,read,draft,intent,token) =>
        {
            if (intent?.Plan is null || !SheetPriceProfileCatalogV1.Code(intent.Reason,1000))
                throw Failure("EST_SEAL_INPUT_INVALID",400);
            var p = await versions.ReadPlan(id,access.ActorId,intent.Plan,token);
            var run = await LoadCalculationRun(access,read,id,p.Run.RunId,token);
            RequireCurrentRun(draft,run,p.Run,intent.ExpectedDraftRevision);
            if (etag != draft.ETag) throw Failure("EST_DRAFT_STALE",412);
            if (p.ExpiresAt <= clock.GetUtcNow() || p.Model != run.Result.Model || p.Revision != draft.DraftRevision ||
                p.LegalEntityKey != draft.LegalEntityKey || p.BaseCd != draft.BaseCd || p.Disclosure.Digest != Disclosure(run).Digest)
                throw Failure("CONTEXT_STALE",412);
            var accepted = Confirm(intent.AcknowledgedAssumptions,p.Assumptions);
            if (intent.AcknowledgedDisclosureDigest != p.Disclosure.Digest) throw Invalid("DISCLOSURE_ACK_MISMATCH");
            var input = FromRun(draft,run);
            var guards = await GuardCalculationSources(access,input,token);
            await RequireMainClaim(access,draft,true,token);
            await prices.LockEstimateDraft(id,token);
            if ((await store.ReadDraft(id,null,token))?.Revision != p.Revision) throw Failure("RUN_NOT_CURRENT",412);
            if (p.ExpiresAt <= clock.GetUtcNow() || p.SourceSetDigest != Sources(run,guards))
                throw Failure("CONTEXT_STALE",412);
            var cut = await CaptureCalculationCut(db,token);
            var previous = await versions.Read(id,null,null,token);
            var parent = previous?.Version.Reference ?? (draft.Parent is { Version: { } copied } origin
                ? new EstimateVersionRefV2(origin.EstimateId,copied.VersionNo,copied.Digest) : null);
            var number = (previous?.Version.Reference.VersionNo ?? 0) + 1;
            var version = new EstimateVersionContentV2(new(id,number,""),p.Run,run.Input,run.Bindings,run.Result,p.PurposeNote,
                accepted,parent,Now(clock),access.ActorId,p.Model,p.Disclosure,p.Disclosure.Digest);
            var existing = await versions.Read(id,null,Business(version),token);
            if (existing != null)
            {
                Decode(existing,run);
                if (existing.Version.PurposeNote != p.PurposeNote) throw EstimateVersionStoreV2.Corrupt();
                return new(existing,await versions.Control(existing.Version.Reference,token),"NO_CHANGE",p, intent.Reason);
            }
            if (number > MaximumRevision) throw Failure("REVISION_EXHAUSTED");
            version = version with { Reference = version.Reference with { Digest = VersionDigest(version) } };
            var data = new EstimateVersionOriginalV2(version,p.Revision,p.SourceSetDigest,guards.ToArray(),cut);
            var control = new EstimateControlV2(version.Reference,1,"AVAILABLE",null,Tag(version.Reference,1),version.CreatedAt);
            await versions.Insert(data,token);
            await versions.AppendControl(control,p.LegalEntityKey,access.ActorId,key,token);
            return new(data,control,"APPLIED",p,intent.Reason);
        },ct);

    public Task<EstimateVersionDecisionV2> WithdrawAsync(Guid id, long number, Guid key, string? etag,
        EstimateWithdrawV2 request, CancellationToken ct = default) =>
        VersionCommand(id,key,etag,"WITHDRAW",number,request,async (access,read,draft,intent,token) =>
        {
            var (data,_,_) = await OpenVersion(access,read,id,number,token);
            var r = data.Version.Reference;
            if (intent?.Version != r || intent.Action != "WITHDRAW" || !SheetPriceProfileCatalogV1.Code(intent.Reason,1000))
                throw Failure("EST_CONTROL_INPUT_INVALID",400);
            await prices.LockEstimateDraft(id,token);
            var current = await versions.Control(r,token);
            if (current.ETag != etag || current.ControlRevision != intent.ExpectedControlRevision)
                throw Failure("EST_CONTROL_STALE",412);
            if (current.State == "WITHDRAWN") return new(data,current,"NO_CHANGE",null,intent.Reason);
            var changed = new EstimateControlV2(r,2,"WITHDRAWN",intent.Reason,Tag(r,2),Now(clock));
            await versions.AppendControl(changed,draft.LegalEntityKey,access.ActorId,key,token);
            return new(data,changed,"APPLIED",null,intent.Reason);
        },ct);
}
