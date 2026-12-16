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
    private sealed record VersionEffect(EstimateVersionOriginalV2 Data, EstimateControlV2 Control, string Outcome,
        EstimateSealPlanV2? Plan, string Reason);

    private Task<EstimateVersionDecisionV2> VersionCommand<T>(Guid id,Guid key,string? etag,string operation,long? number,T request,
        Func<OperationsAccessV1,OperationsAccessV1,EstimateFullDraftV2,T,CancellationToken,Task<VersionEffect>> decide,CancellationToken ct)
    {
        if (key == Guid.Empty) throw Failure("EST_DRAFT_COMMAND_KEY_REQUIRED",400);
        var intent = OperationsOwnerV1.Freeze(request);
        var input = Encode(new { operation, id, number, etag, hash = CommercialCanonicalV1.Digest("EST-VERSION-COMMAND-2",intent) });
        return Retry(() => DraftAccess<EstimateVersionDecisionV2>(true,async (access,read,token) =>
        {
            await prices.LockEstimateCommand(key,token);
            await ReadFull(access,read,id,null,token);
            if (number is long n) await OpenVersion(access,read,id,n,token);
            if (await ReadVersionCommand(access,read,key,token) is { } original)
            {
                if (!Matches(original.Original,input)) throw Failure("KEY_REUSED_WITH_DIFFERENT_INTENT");
                return new(original.Receipt,true);
            }
            if (await ReadDraftCommand(access,read,key,token) != null ||
                await ReadCalculationCommand(access,read,key,token) != null || await Load(access,read,key,token) != null)
                throw Failure("KEY_REUSED_WITH_DIFFERENT_INTENT");
            var draft = await ManageVersion(access,read,id,token);
            if (string.IsNullOrEmpty(etag)) throw Failure("EST_DRAFT_PRECONDITION_REQUIRED",428);
            var effect = await decide(access,read,draft,intent,token);
            var version = effect.Data.Version;
            var receipt = new EstimateVersionReceiptV2(key,operation,effect.Outcome,id,effect.Data.DraftRevision,version.Run,
                version.Reference,effect.Control,effect.Plan == null ? null : CommercialCanonicalV1.Digest("EST-SEAL-PLAN-2",effect.Plan),
                version.Disclosure.Digest,Now(clock),"");
            receipt = receipt with { ReceiptHash = HashWithout("EST-CMD-2",receipt,"receiptHash") };
            await journal.Store(VersionOwner,CalculationContract,key,access.ActorId,input,receipt,[id,version.Run.RunId],
                new { access.ActorId,access.ReadScopeVersion,operation,receipt.Outcome,version.Reference,
                    effect.Control.ControlRevision,effect.Reason,receipt.ReceiptHash },token);
            return new(receipt,false);
        },ct),ct);
    }

    private async Task<(Original Original,EstimateVersionReceiptV2 Receipt)?> ReadVersionCommand(OperationsAccessV1 access,
        OperationsAccessV1 read,Guid key,CancellationToken ct)
    {
        var original = await journal.ReadCommitted(VersionOwner,key,ct);
        if (original == null) return null;
        if (original.Actor != access.ActorId || original.Contract != CalculationContract || original.State != "COMMITTED") throw Missing();
        var receipt = JsonSerializer.Deserialize<EstimateVersionReceiptV2>(original.Result);
        if (receipt?.Version == null || receipt.Control == null || receipt.Run == null || receipt.CommandKey != key ||
            !original.Objects.SequenceEqual([receipt.EstimateId,receipt.Run.RunId])) throw EstimateVersionStoreV2.Corrupt();
        var (data,_,_) = await OpenVersion(access,read,receipt.EstimateId,receipt.Version.VersionNo,ct);
        if (data.Version.Reference != receipt.Version || data.Version.Run != receipt.Run ||
            data.DraftRevision != receipt.DraftRevision || data.Version.Disclosure.Digest != receipt.DisclosureDigest ||
            await versions.Control(receipt.Version,ct,receipt.Control.ControlRevision) != receipt.Control ||
            receipt.ReceiptHash != HashWithout("EST-CMD-2",receipt,"receiptHash")) throw EstimateVersionStoreV2.Corrupt();
        return (original,receipt);
    }

    private async Task<(EstimateVersionOriginalV2 Data, EstimateFullDraftV2 Original, EstimateCalculationRunV2 Run)>
        OpenVersion(OperationsAccessV1 access,OperationsAccessV1 read,Guid id,long number,CancellationToken ct)
    {
        await ReadFull(access,read,id,null,ct);
        var data = await versions.Read(id,number,null,ct) ?? throw Missing();
        var (_,draft) = await ReadFull(access,read,id,data.DraftRevision,ct);
        var run = await LoadCalculationRun(access,read,id,data.Version.Run.RunId,ct);
        Decode(data,run);
        return (data,draft,run);
    }

    private async Task<EstimateFullDraftV2> CopyVersion(OperationsAccessV1 access,OperationsAccessV1 read,
        EstimateFullDraftV2 head,EstimateSealedVersionRefV2 reference,CancellationToken ct)
    {
        var data = await versions.Read(head.EstimateId,reference.VersionNo,null,ct);
        if (data is null)
        {
            if (draftOriginals is null) throw Missing();
            return await draftOriginals.SealedVersion(access,head,reference,ct);
        }
        if (data.Version.Reference.Digest != reference.Digest) throw Missing();
        var row = await store.ReadDraft(head.EstimateId,data.DraftRevision,ct) ?? throw Missing();
        if (!await read.CanAccessEstimateDraft(row.Creator,row.DepartmentId,ct)) throw Missing();
        var original = row.Original().Full ?? throw Missing();
        await store.RequireFullMetadata(original,ct);
        await versions.Control(data.Version.Reference,ct);
        return original with { Body = data.Version.Body, Bindings = data.Version.Bindings };
    }

    public Task<EstimateVersionReadV2> ReadVersionAsync(Guid id,long number,CancellationToken ct = default) =>
        DraftAccess<EstimateVersionReadV2>(false,async (access,read,token) =>
        {
            var (data,_,_) = await OpenVersion(access,read,id,number,token);
            var control = await versions.Control(data.Version.Reference,token);
            var head = await store.ReadDraft(id,null,token);
            return new(data.Version,control,control.State == "WITHDRAWN" ? "REVOKED" : "UNKNOWN",
                Now(clock),head?.Revision != data.DraftRevision);
        },ct);

    public Task<EstimateVersionListV2> QueryVersionsAsync(Guid id,EstimateVersionQueryV2 request,CancellationToken ct = default) =>
        DraftAccess<EstimateVersionListV2>(false,async (access,read,token) =>
        {
            await ReadFull(access,read,id,null,token);
            if (request == null || request.Limit is < 1 or > 100 || request.BeforeVersionNo is <= 0 or > MaximumRevision)
                throw Failure("EST_VERSION_QUERY_INVALID",400);
            var numbers = await versions.Numbers(id,request,token);
            var result = new List<EstimateVersionSummaryV2>();
            foreach (var n in numbers.Take(request.Limit))
            {
                var (data,_,_) = await OpenVersion(access,read,id,n,token);
                var v = data.Version;
                var control = await versions.Control(v.Reference,token);
                result.Add(new(v.Reference,v.PurposeNote,control.State,control.ControlRevision,control.ETag,v.CreatedAt));
            }
            return new(result.ToArray(),numbers.Length > request.Limit ? result[^1].Reference.VersionNo : null);
        },ct);
}
