using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using Microsoft.AspNetCore.DataProtection;
using static CP6.Core.Services.Erp.EstimateDraftRulesV2;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

public sealed partial class EstimateSheetPriceOwnerV2
{
    private const string CalculationOwner = "Main.Erp.EstimateCalculation.v2";
    private const string CalculationContract = "EST-CMD/2";
    private readonly EstimateCalculationStoreV2 calculations = new(db);
    private readonly IDataProtector calculationHistory = protection.CreateProtector("Main.Erp.EstimateCalculation.Run.v2");

    public static EstimateCalculationHeadV2 DescribeCalculation(EstimateFullDraftV2 draft) =>
        new EstimateCalculationInputV2(draft).Head;

    public Task<(EstimateCalculationRunV2 Run, EstimateCalculationReceiptV2 Receipt, bool Replayed)> CalculateFullDraftAsync(
        Guid estimateId, Guid key, string? etag, EstimateCalculateV2 request, CancellationToken ct = default)
    {
        if (key == Guid.Empty) throw Failure("EST_DRAFT_COMMAND_KEY_REQUIRED", 400);
        var fingerprint = Encode(new { route = "POST /api/main/v2/estimates/{id}/calculations", estimateId, etag,
            hash = CommercialCanonicalV1.Digest("EST-CALCULATE-COMMAND-2", request) });
        return Retry(() => DraftAccess(true, async (access, read, token) =>
        {
            await prices.LockEstimateCommand(key, token);
            if (await ReadCalculationCommand(access, read, key, token) is { } original)
            {
                if (original.Receipt.EstimateId != estimateId) await ReadFull(access, read, estimateId, null, token);
                if (!Matches(original.Original, fingerprint)) throw Failure("KEY_REUSED_WITH_DIFFERENT_INTENT");
                return (original.Run, original.Receipt, true);
            }

            var (row, draft) = await ReadFull(access, read, estimateId, null, token);
            if (await ReadDraftCommand(access, read, key, token) is not null || await Load(access, read, key, token) is not null ||
                await ReadVersionCommand(access, read, key, token) is not null)
                throw Failure("KEY_REUSED_WITH_DIFFERENT_INTENT");
            var write = await access.ActionAsync(Resource, "edit", token);
            if (!await write.CanAccessEstimateDraft(row.Creator, row.DepartmentId, token)) throw Missing();
            write.RequireAmountWrite();
            write.RequirePriceWrite();
            await prices.RequireEstimateBase(access, draft.LegalEntityKey, draft.BaseCd, manage: true, token);
            if (string.IsNullOrEmpty(etag)) throw Failure("EST_DRAFT_PRECONDITION_REQUIRED", 428);
            if (etag != draft.ETag) throw Failure("EST_DRAFT_STALE", 412);

            var input = new EstimateCalculationInputV2(draft);
            if (request is null || !SheetPriceProfileCatalogV1.Digest(request.ExpectedInputDigest) ||
                !SheetPriceProfileCatalogV1.Digest(request.ExpectedFormulaDigest) ||
                !SheetPriceProfileCatalogV1.Code(request.Reason, 1000))
                throw Failure("EST_CALCULATION_REQUEST_INVALID", 400);
            if (request.ExpectedDraftRevision != draft.DraftRevision || request.ExpectedInputDigest != input.Head.InputDigest)
                throw Failure("EST_DRAFT_STALE", 412);
            if (request.FormulaVersion != input.Head.Model.FormulaVersion ||
                request.ExpectedFormulaDigest != input.Head.Model.FormulaDigest)
                throw Invalid("FORMULA_POLICY_MISMATCH");
            var result = EstimateCalculationMathV2.Calculate(input);
            await calculations.RequireCatalog(token);
            var guards = await GuardCalculationSources(access, input, token);
            await RequireMainClaim(access, draft, requireCurrent: true, token);
            await prices.LockEstimateDraft(estimateId, token);
            if ((await store.ReadDraft(estimateId, null, token))?.Revision != row.Revision)
                throw Failure("EST_DRAFT_STALE", 412);
            var cut = await CaptureCalculationCut(db, token);

            var existing = await calculations.Find(estimateId, draft.DraftRevision, input.Head.InputDigest,
                input.Head.Model.FormulaDigest, token);
            EstimateCalculationRunV2 run;
            if (existing is not null)
            {
                run = OpenCalculationRun(existing, input);
            }
            else
            {
                var runNo = await calculations.Next(estimateId, token);
                if (runNo > MaximumRevision) throw Failure("EST_RUN_NUMBER_EXHAUSTED");
                var resultDigest = CommercialCanonicalV1.Digest("EST-RESULT-2", result);
                run = new(new(Guid.NewGuid(), runNo, input.Head.InputDigest, resultDigest), estimateId,
                    draft.DraftRevision, draft.Body, input.Bindings, draft.MainSource, cut, guards.ToArray(),
                    result, clock.GetUtcNow(), access.ActorId);
                var body = CommercialCanonicalV1.Data(run);
                await calculations.Insert(run, calculationHistory.Protect(body), Digest(body), token);
            }

            var receipt = new EstimateCalculationReceiptV2(key, estimateId, draft.DraftRevision, draft.ETag,
                run.Reference, run.FormulaDigest);
            await journal.Store(CalculationOwner, CalculationContract, key, access.ActorId, fingerprint, receipt,
                [estimateId, run.Reference.RunId], new { access.ActorId, access.ReadScopeVersion,
                    draft.DraftRevision, estimateId, run.Reference, request.Reason }, token);
            return (run, receipt, false);
        }, ct), ct);
    }

    public Task<EstimateCalculationRunV2> ReadCalculationAsync(Guid estimateId, Guid runId, CancellationToken ct = default) =>
        DraftAccess(false, (access, read, token) => LoadCalculationRun(access, read, estimateId, runId, token), ct);

    public async Task<(object Receipt, string ETag)> RecoverDraftOrCalculationAsync(Guid key, CancellationToken ct = default)
    {
        var (receipt, etag, _) = await RecoverEstimateCommandAsync(key, ct);
        return (receipt, etag);
    }

    public Task<(object Receipt, string ETag, string? VersionIntentDigest)> RecoverEstimateCommandAsync(
        Guid key, CancellationToken ct = default) =>
        DraftAccess<(object, string, string?)>(false, async (access, read, token) =>
        {
            if (await ReadDraftCommand(access, read, key, token) is { } draft)
                return (draft.Receipt, draft.Receipt.ETag, null);
            if (await ReadCalculationCommand(access, read, key, token) is { } calc)
                return (calc.Receipt, calc.Receipt.ETag, null);
            if (await ReadVersionCommand(access, read, key, token) is { } version)
                return (version.Receipt, version.Receipt.Control.ETag, VersionIntentDigest(version.Original,version.Receipt));
            throw Missing();
        }, ct);

    private async Task<(Original Original, EstimateCalculationReceiptV2 Receipt, EstimateCalculationRunV2 Run)?>
        ReadCalculationCommand(OperationsAccessV1 access, OperationsAccessV1 read, Guid key, CancellationToken ct)
    {
        var original = await journal.Read(CalculationOwner, key, ct);
        if (original is null) return null;
        if (original.Actor != access.ActorId || original.Contract != CalculationContract || original.State != "COMMITTED")
            throw Missing();
        var receipt = JsonSerializer.Deserialize<EstimateCalculationReceiptV2>(original.Result);
        if (receipt is null || receipt.CommandKey != key || receipt.Reference is null ||
            !original.Objects.SequenceEqual([receipt.EstimateId, receipt.Reference.RunId]))
            throw Failure("EST_CALCULATION_ORIGINAL_UNPROVEN", 503);
        var run = await LoadCalculationRun(access, read, receipt.EstimateId, receipt.Reference.RunId, ct);
        if (receipt.Reference != run.Reference || receipt.DraftRevision != run.DraftRevision ||
            receipt.ETag != $"\"EST-DRAFT:{run.EstimateId:D}:{run.DraftRevision}\"" || receipt.FormulaDigest != run.FormulaDigest)
            throw Failure("EST_CALCULATION_ORIGINAL_UNPROVEN", 503);
        return (original, receipt, run);
    }

    private async Task<EstimateCalculationRunV2> LoadCalculationRun(OperationsAccessV1 access, OperationsAccessV1 read,
        Guid estimateId, Guid runId, CancellationToken ct)
    {
        await ReadFull(access, read, estimateId, null, ct);
        if (runId == Guid.Empty) throw Missing();
        await calculations.RequireCatalog(ct);
        var row = await calculations.Read(estimateId, runId, ct) ?? throw Missing();
        var (_, draft) = await ReadFull(access, read, estimateId, row.DraftRevision, ct);
        return OpenCalculationRun(row, new(draft));
    }

    private EstimateCalculationRunV2 OpenCalculationRun(EstimateCalculationStoreV2.Row row, EstimateCalculationInputV2 input)
    {
        EstimateCalculationRunV2? run;
        try
        {
            var bytes = calculationHistory.Unprotect(row.Body);
            if (Digest(bytes) != row.BodyDigest) throw Failure("EST_CALCULATION_ORIGINAL_UNPROVEN", 503);
            run = JsonSerializer.Deserialize<EstimateCalculationRunV2>(bytes, CommercialCanonicalV1.Json);
        }
        catch (Exception error) when (error is JsonException or CryptographicException)
        {
            throw new OrderPriceCorrectionException("EST_CALCULATION_ORIGINAL_UNPROVEN", 503, error);
        }
        if (run is null || run.EstimateId != input.Draft.EstimateId || run.DraftRevision != input.Head.DraftRevision ||
            run.Reference != new EstimateCalculationRunRefV2(row.RunId, row.RunNo, row.InputDigest, row.ResultDigest) ||
            row.InputDigest != input.Head.InputDigest || run.MainSource != input.Draft.MainSource ||
            run.Result.Model.SchemaVersion != input.Head.Model.SchemaVersion ||
            run.Result.Model.Profile != input.Head.Model.Profile || run.Result.Model.ProfileRevision != input.Head.Model.ProfileRevision ||
            row.FormulaDigest != run.FormulaDigest ||
            CommercialCanonicalV1.Digest("EST-RESULT-2", run.Result) != row.ResultDigest)
            throw Failure("EST_CALCULATION_ORIGINAL_UNPROVEN", 503);
        return run;
    }
}
