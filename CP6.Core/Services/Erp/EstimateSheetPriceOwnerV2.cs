using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

public sealed partial class EstimateSheetPriceOwnerV2(CP6Context db, SheetPricePublicationV1 prices,
    IDataProtectionProvider protection, TimeProvider clock, ManufacturingRateOwnerV1? manufacturingRates = null,
    EngineeringBaselineOwnerV1? engineeringBaselines = null, EngineeringRoutingOwnerV1? engineeringRoutes = null)
{
    public const string Resource = "erp-estimate-calc";
    private const string Owner = "Main.Erp.EstimateSheetPrice.v2";
    private const string Contract = "Main.Erp.EstimateSheetPrice.Run.v2";
    private readonly IDataProtector history = protection.CreateProtector(Contract);
    private readonly MainOwnerOperationJournalV1 journal = new(db);
    private readonly EstimateSheetPriceStoreV2 store = new(db);

    private sealed record StoredPriceRun(EstimateSheetPriceRunV2 Run, EstimateSheetPriceCalculateV2 Command, long DraftRevision = 0);

    // 估算草稿写入方走独立入口。计价请求和查价票据不能写草稿原件。
    internal Task<long> RecordDraftCoverageAsync(EstimatePriceDraftCoverageV2 draft, long expectedRevision,
        CancellationToken ct = default)
    {
        var original = Freeze(draft);
        if (original is null || original.Full is not null || original.EstimateId == Guid.Empty || expectedRevision is < 0 or long.MaxValue ||
            !SheetPriceProfileCatalogV1.Code(original.LegalEntityKey, 64) || !SheetPriceProfileCatalogV1.Code(original.BaseCd, 10) ||
            original.Customer is null || original.Customer.Owner != BusinessPartnerIdentityOwnerV1.Owner ||
            original.Customer.Id == Guid.Empty ||
            !SheetPriceProfileCatalogV1.Revision(original.Customer.Version) || !SheetPriceProfileCatalogV1.Digest(original.Customer.Digest) ||
            original.Materials is not { Length: > 0 and <= 200 } || original.Quantities is not { Length: > 0 and <= 8 } ||
            original.Materials.Any(x => x is null || x.MaterialId == Guid.Empty || !Composition(x.Composition) ||
                !Reference(x.Source) || x.Source.Purpose != "MATERIAL") ||
            original.Materials.Select(x => x.MaterialId).Distinct().Count() != original.Materials.Length ||
            original.Quantities.Select(x => EstUnits(x, positive: true)).Distinct().Count() != original.Quantities.Length)
            throw Failure("EST_PRICE_DRAFT_INVALID", 422);
        original = original with { Materials = original.Materials.OrderBy(x => x.MaterialId).ToArray() };

        return prices.WriteForEstimate(async (access, token) =>
        {
            var read = await RequireEstimateRead(access, token);
            await prices.LockEstimateDraft(original.EstimateId, token);
            var head = await store.ReadDraft(original.EstimateId, null, token);
            var prior = head is null ? null : await ReadDraftOriginal(access, read, head, original.EstimateId, token);
            if (prior is null && expectedRevision != 0) throw Missing();

            var write = await access.ActionAsync(Resource, head is null ? "add" : "edit", token);
            var creator = head?.Creator ?? access.ActorId;
            var department = head is null ? write.EstimateDepartmentId : head.DepartmentId;
            if (!await write.CanAccessEstimateDraft(creator, department, token)) throw Missing();
            await prices.RequireEstimateDraftSources(access, original, token);
            if ((head?.Revision ?? 0) != expectedRevision) throw Failure("EST_PRICE_DRAFT_STALE");
            if (prior?.Full is not null) throw Failure("EST_FULL_DRAFT_WRITER_REQUIRED");
            if (prior is not null && (prior.LegalEntityKey != original.LegalEntityKey ||
                prior.BaseCd != original.BaseCd || prior.Customer?.Id != original.Customer.Id))
                throw Failure("EST_PRICE_DRAFT_SCOPE_CHANGED");

            var revision = expectedRevision + 1;
            await store.InsertDraft(original, revision, creator, department, token);
            return revision;
        }, ct);
    }

    public Task<EstimatePaperPriceReadV2> LookupAsync(EstimatePriceLookupV2 lookup, CancellationToken ct = default)
    {
        var original = ValidateLookup(Freeze(lookup));
        return prices.ReadForEstimate(async (access, token) =>
        {
            var read = await RequireEstimateRead(access, token);
            var (head, draft) = await LoadDraft(access, read, original.EstimateId, null, token);
            RequireDraftScope(draft, original);
            var material = draft.Materials.SingleOrDefault(x => x.MaterialId == original.Criteria.Material!.MaterialId);
            if (material is null || !MatchesDraftLine(draft, material, original))
                throw Failure("EST_PRICE_COVERAGE_INCOMPLETE", 422);
            return await prices.LookupEstimate(access, original, head.Revision, token);
        }, ct);
    }

    public Task<EstimateSheetPriceRunV2> CalculateAsync(Guid commandKey, EstimateSheetPriceCalculateV2 command, CancellationToken ct = default)
    {
        if (commandKey == Guid.Empty) throw Failure("EST_PRICE_COMMAND_KEY_REQUIRED", 400);
        var original = ValidateCommand(Freeze(command));
        return Retry(() => prices.WriteForEstimate(async (access, token) =>
        {
            var read = await RequireEstimateRead(access, token);
            // 相同租户、估算命令键只有一个决定。先读取原件并复用普通读门，再判键异体。
            await prices.LockEstimateCommand(commandKey, token);
            var requestDigest = Digest(Intent(access.ActorId, original));
            var request = Encode(new { requestDigest });
            var recovered = await Load(access, read, commandKey, token);
            if (recovered is { } decided)
            {
                if (!Matches(decided.Entry, request)) throw Failure("KEY_REUSED_WITH_DIFFERENT_INTENT");
                return decided.Stored.Run;
            }

            var draftDecision = await ReadDraftCommand(access, read, commandKey, token);
            var calculationDecision = await ReadCalculationCommand(access, read, commandKey, token);
            var head = await store.ReadDraft(original.EstimateId, null, token) ?? throw Missing();
            if (!await read.CanAccessEstimateDraft(head.Creator, head.DepartmentId, token)) throw Missing();
            var fullDraft = head.Original().Full is not null;
            if (!fullDraft)
            {
                await prices.LockEstimateDraft(original.EstimateId, token);
                head = await store.ReadDraft(original.EstimateId, null, token) ?? throw Missing();
            }
            var draft = await ReadDraftOriginal(access, read, head, original.EstimateId, token);
            if (draftDecision is not null || calculationDecision is not null ||
                await ReadVersionCommand(access, read, commandKey, token) is not null)
                throw Failure("KEY_REUSED_WITH_DIFFERENT_INTENT");
            foreach (var line in original.Materials)
                RequireDraftScope(draft, line.Lookup);
            if (!HasExactDraftCoverage(draft, original)) throw Failure("EST_PRICE_COVERAGE_INCOMPLETE", 422);
            if (draft.Full is { } full)
            {
                await RequireMainClaim(access, full, requireCurrent: true, token);
                RequireFullDraftPaperInputs(full, original);
            }

            var edit = await access.ActionAsync(Resource, "add", token);
            if (!await edit.CanAccessEstimateDraft(head.Creator, head.DepartmentId, token)) throw Missing();
            edit.RequirePriceWrite();
            edit.RequireAmountWrite();
            var adoptions = await prices.GuardEstimates(access, original.Materials, head.Revision, "CALCULATE", requestDigest, token);
            if (draft.Full is { } complete)
            {
                // 完整草稿先固定来源 Owner 闭包，再持 EST 当前修订锁到提交。
                await prices.LockEstimateDraft(original.EstimateId, token);
                if ((await store.ReadDraft(original.EstimateId, null, token))?.Revision != head.Revision)
                    throw Failure("EST_PRICE_DRAFT_STALE");
                var bindings = complete.Bindings.ToDictionary(x => x.Reference.BindingId);
                if (adoptions.Any(x => bindings[x.BindingId].Source != x.Price.Source ||
                    bindings[x.BindingId].PaperCoverageEvidence?.CoveragePolicy != x.Price.PaperCoverageEvidence.CoveragePolicy))
                    throw Failure("EST_PRICE_COVERAGE_INCOMPLETE", 422);
            }
            var tiers = Calculate(draft.Quantities, original.Materials, adoptions.Select(x => x.Price).ToArray());
            var run = new EstimateSheetPriceRunV2(commandKey, original.EstimateId, requestDigest, adoptions, tiers, clock.GetUtcNow());
            foreach (var line in adoptions)
                foreach (var source in line.Guards.Select(x => x.Source))
                    await store.Bind(commandKey, line.BindingId, access.ActorId, source, token);

            var originalResult = history.Protect(JsonSerializer.SerializeToUtf8Bytes(new StoredPriceRun(run, original, head.Revision),
                SheetPriceProfileCatalogV1.Wire));
            var priceIds = run.Materials.Select(x => x.Price.Original.Reference.PriceId).Distinct().ToArray();
            await journal.Store(Owner, Contract, commandKey, access.ActorId, request, originalResult, priceIds,
                new { access.ActorId, access.ReadScopeVersion, requestDigest, run.EstimateId, draftRevision = head.Revision,
                    effect = "MATERIAL_COST_RUN" }, token);
            return run;
        }, ct), ct);
    }

    public Task<EstimateSheetPriceRunV2> RecoverAsync(Guid key, CancellationToken ct = default) =>
        prices.ReadForEstimate(async (access, token) =>
        {
            var read = await RequireEstimateRead(access, token);
            var entry = await Load(access, read, key, token) ?? throw Missing();
            return entry.Stored.Run;
        }, ct);

    internal Task<IReadOnlyDictionary<Guid, long>> ObserveSourceChanges(Guid commandKey, CancellationToken ct = default) =>
        prices.ReadForEstimate<IReadOnlyDictionary<Guid, long>>(async (access, token) =>
        {
            var read = await RequireEstimateRead(access, token);
            var entry = await Load(access, read, commandKey, token) ?? throw Missing();
            var result = new Dictionary<Guid, long>();
            foreach (var line in entry.Stored.Run.Materials)
                result.Add(line.BindingId, await store.ObservationGeneration(commandKey, line.BindingId, access.ActorId, token));
            // 代次推进只表示应实查 Owner。任何旧通知都不能在本处恢复可用。
            return result;
        }, ct);

    internal Task<string> ReplaySourceNotice(Guid eventId, byte[] originalBody, CancellationToken ct = default)
    {
        if (eventId == Guid.Empty || originalBody is not { Length: > 0 and <= 16_384 })
            throw Failure("EST_SOURCE_NOTICE_INVALID", 400);
        var delivered = originalBody.ToArray();
        return Retry(() => prices.WriteForEstimate(async (access, token) =>
        {
            await RequireEstimateRead(access, token, checkDraftScope: false);
            await store.RequireCatalog(token);
            var original = await store.ReadOutbox(eventId, token) ?? throw Missing();
            using var doc = JsonDocument.Parse(original.Body);
            var source = doc.RootElement.GetProperty("source").Deserialize<EstimatePriceSourceRefV2>(CommercialCanonicalV1.Json);
            if (source is null || doc.RootElement.GetProperty("eventId").GetGuid() != eventId || Digest(original.Body) != original.Digest)
                throw Failure("EST_SOURCE_NOTICE_UNPROVEN", 503);
            await prices.RequireNoticeOriginal(access, original.PriceId, source, token);
            return await store.Notice(eventId, source, original.Body, original.Digest, delivered, token);
        }, ct), ct);
    }

    private async Task<(Original Entry, StoredPriceRun Stored)?> Load(OperationsAccessV1 access, OperationsAccessV1 read,
        Guid key, CancellationToken ct)
    {
        var original = await journal.Read(Owner, key, ct);
        if (original is null) return null;
        if (original.Actor != access.ActorId || original.Contract != Contract || original.State != "COMMITTED") throw Missing();
        StoredPriceRun? stored;
        try
        {
            var bytes = JsonSerializer.Deserialize<byte[]>(original.Result);
            stored = bytes is null ? null : JsonSerializer.Deserialize<StoredPriceRun>(history.Unprotect(bytes), SheetPriceProfileCatalogV1.Wire);
        }
        catch (Exception error) when (error is CryptographicException or JsonException)
        { throw Failure("EST_PRICE_ORIGINAL_UNPROVEN", 503); }
        if (stored is null || stored.Run.CommandKey != key || stored.Run.Materials.Length != stored.Command.Materials.Length)
            throw Failure("EST_PRICE_ORIGINAL_UNPROVEN", 503);
        // 历史恢复读取决定时的不可变估算版本，仍按当前权限核可见性。
        if (stored.DraftRevision <= 0) throw Missing();
        var (_, draft) = await LoadDraft(access, read, stored.Run.EstimateId, stored.DraftRevision, ct);
        foreach (var line in stored.Command.Materials)
            RequireDraftScope(draft, line.Lookup);
        foreach (var (use, line) in stored.Run.Materials.Zip(stored.Command.Materials))
            await prices.RequireEstimateHistory(access, use, line.Lookup, ct);
        var ids = draft.Materials.Select(x => x.MaterialId).ToArray();
        if (stored.Command.EstimateId != draft.EstimateId || !HasExactDraftCoverage(draft, stored.Command) ||
            !stored.Run.Materials.Select(x => x.MaterialId).SequenceEqual(ids) ||
            !stored.Run.Tiers.Select(x => x.Quantity).SequenceEqual(draft.Quantities) ||
            stored.Run.Tiers.Any(tier => !tier.Materials.Select(x => x.MaterialId).SequenceEqual(ids)))
            throw Failure("EST_PRICE_ORIGINAL_UNPROVEN", 503);
        return (original, stored);
    }

    private async Task<(EstimateSheetPriceStoreV2.DraftRow Head, EstimatePriceDraftCoverageV2 Draft)> LoadDraft(
        OperationsAccessV1 access, OperationsAccessV1 read, Guid id, long? revision, CancellationToken ct)
    {
        var head = await store.ReadDraft(id, revision, ct) ?? throw Missing();
        return (head, await ReadDraftOriginal(access, read, head, id, ct));
    }

    private async Task<EstimatePriceDraftCoverageV2> ReadDraftOriginal(OperationsAccessV1 access, OperationsAccessV1 read,
        EstimateSheetPriceStoreV2.DraftRow row, Guid id, CancellationToken ct)
    {
        if (!await read.CanAccessEstimateDraft(row.Creator, row.DepartmentId, ct)) throw Missing();
        var draft = row.Original();
        if (draft.EstimateId != id) throw Missing();
        if (draft.Full is { } full)
        {
            await store.RequireFullCatalog(ct);
            await store.RequireFullMetadata(full, ct);
            await RequireDraftDisclosure(access, full, ct);
        }
        else
            await prices.RequireEstimateDraftSources(access, draft, ct);
        return draft;
    }

    private static void RequireDraftScope(EstimatePriceDraftCoverageV2 draft, EstimatePriceLookupV2 lookup)
    {
        if (lookup.EstimateId != draft.EstimateId || lookup.LegalEntityKey != draft.LegalEntityKey ||
            lookup.BaseCd != draft.BaseCd || draft.Customer is null || lookup.Criteria.CustomerBpId != draft.Customer.Id)
            throw Missing();
    }

    private static void RequireFullDraftPaperInputs(EstimateFullDraftV2 full, EstimateSheetPriceCalculateV2 command)
    {
        var body = full.Body;
        var bindings = full.Bindings.ToDictionary(x => x.Reference.BindingId);
        var materialLines = body.CostLines.Where(x => x.Kind == "MATERIAL").ToLookup(x => x.MaterialId);
        var costed = body.Materials.Where(x => x.CostDisposition == "COSTED").Select(x => x.MaterialId).Order().ToArray();
        if (!costed.SequenceEqual(command.ExpectedMaterialIds) || full.MainSource?.Customer is not null && body.Customer is null)
            throw Failure("EST_PRICE_COVERAGE_INCOMPLETE", 422);
        foreach (var adopted in command.Materials)
        {
            var material = adopted.Lookup.Criteria.Material!;
            if (materialLines[material.MaterialId].ToArray() is not [var line] ||
                line.Mode != adopted.UsageMode || line.GrossUsage != adopted.Usage || line.UsageReason != adopted.UsageReason ||
                line.Rate is not { } expected || expected.BindingId != adopted.BindingId ||
                !bindings.TryGetValue(expected.BindingId, out var binding) ||
                binding.PaperCoverageEvidence is not { } coverage ||
                SelectorDigest(coverage.Criteria) != SelectorDigest(adopted.Lookup.Criteria) ||
                coverage.DependencyRoles != adopted.Lookup.DependencyRoles)
                throw Failure("EST_PRICE_COVERAGE_INCOMPLETE", 422);
        }
    }

    private static bool HasExactDraftCoverage(EstimatePriceDraftCoverageV2 draft, EstimateSheetPriceCalculateV2 command) =>
        command.Materials.Length == draft.Materials.Length &&
        draft.Materials.Select(x => x.MaterialId).SequenceEqual(command.ExpectedMaterialIds) &&
        draft.Materials.Zip(command.Materials).All(x => MatchesDraftLine(draft, x.First, x.Second.Lookup));

    private static bool MatchesDraftLine(EstimatePriceDraftCoverageV2 draft, EstimatePriceDraftMaterialV2 material,
        EstimatePriceLookupV2 lookup) =>
        lookup.Criteria.Material!.MaterialId == material.MaterialId && lookup.Criteria.PaperComposition == material.Composition &&
        lookup.Dependencies.Single(x => x.Binding == lookup.DependencyRoles.Material).Source == material.Source &&
        lookup.Criteria.Quantities.SequenceEqual(draft.Quantities);

    private async Task<OperationsAccessV1> RequireEstimateRead(OperationsAccessV1 access, CancellationToken ct,
        bool checkDraftScope = true)
    {
        if (!access.OwnsContext(db)) throw Failure("OWNER_PARTICIPANT_UNPROVEN", 503);
        var read = await access.SourceAsync(Resource, ct);
        read.RequirePriceRead();
        read.RequireAmountRead();
        if (checkDraftScope && !await read.HasEstimateDraftScope(ct)) throw Missing();
        return read;
    }

    private static EstimateSheetPriceCalculateV2 ValidateCommand(EstimateSheetPriceCalculateV2? command)
    {
        if (command is null || command.EstimateId == Guid.Empty || command.Materials is not { Length: > 0 and <= 200 } ||
            command.ExpectedMaterialIds is not { Length: > 0 and <= 200 } ||
            command.ExpectedMaterialIds.Any(x => x == Guid.Empty) ||
            command.ExpectedMaterialIds.Distinct().Count() != command.ExpectedMaterialIds.Length ||
            command.Materials.Any(x => x is null || x.BindingId == Guid.Empty || x.Lookup is null ||
                x.Lookup.EstimateId != command.EstimateId || x.LookupTicket is not { Length: > 0 and <= 65_536 } ||
                x.UsageMode is not ("PER_OUTPUT" or "PER_LOT") || !SheetPriceProfileCatalogV1.Code(x.UsageReason, 1000)) ||
            command.Materials.Select(x => x.BindingId).Distinct().Count() != command.Materials.Length)
            throw Failure("EST_PRICE_COMMAND_INVALID", 400);

        var lines = command.Materials.Select(line =>
        {
            _ = EstUnits(line.Usage, positive: true);
            return line with { Lookup = ValidateLookup(line.Lookup) };
        }).OrderBy(x => x.Lookup.Criteria.Material!.MaterialId).ToArray();

        var first = lines[0].Lookup;
        if (lines.Any(x => x.Lookup.Criteria.ProductReference != first.Criteria.ProductReference ||
                x.Lookup.Criteria.BasisDate != first.Criteria.BasisDate || x.Lookup.Criteria.Currency != first.Criteria.Currency ||
                x.Lookup.Criteria.OutputUnit != first.Criteria.OutputUnit))
            throw Failure("EST_PRICE_COVERAGE_INCOMPLETE", 422);
        return command with { ExpectedMaterialIds = command.ExpectedMaterialIds.Order().ToArray(), Materials = lines };
    }

    private static async Task<T> Retry<T>(Func<Task<T>> body, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await body(); }
            catch (OrderPriceCorrectionException error) when (ContainsConfirmedAbort(error))
            {
                if (attempt == 1) throw Failure("TECHNICAL_RETRY", 503);
                ct.ThrowIfCancellationRequested();
            }
        }
    }

    private static bool ContainsConfirmedAbort(OrderPriceCorrectionException error)
    {
        // 外层 Owner 把提交异常和随后的回滚异常合并时，以先收到的服务器结果为准。
        var original = error.GetBaseException();
        if (original is AggregateException { InnerExceptions.Count: > 0 } composite)
            original = composite.InnerExceptions[0].GetBaseException();
        return original is PostgresException
            { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected };
    }
}
