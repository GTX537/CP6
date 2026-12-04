using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

public sealed class EstimateSheetPriceOwnerV2(CP6Context db, SheetPricePublicationV1 prices,
    IDataProtectionProvider protection, TimeProvider clock)
{
    public const string Resource = "erp-estimate-calc";
    private const string Owner = "Main.Erp.EstimateSheetPrice.v2";
    private const string Contract = "Main.Erp.EstimateSheetPrice.Run.v2";
    private readonly IDataProtector history = protection.CreateProtector(Contract);
    private readonly MainOwnerOperationJournalV1 journal = new(db);
    private readonly EstimateSheetPriceStoreV2 store = new(db);

    private sealed record StoredPriceRun(EstimateSheetPriceRunV2 Run, EstimateSheetPriceCalculateV2 Command);

    public Task<EstimatePaperPriceReadV2> LookupAsync(EstimatePriceLookupV2 lookup, CancellationToken ct = default)
    {
        var original = ValidateLookup(Freeze(lookup));
        return prices.ReadForEstimate(async (access, token) =>
        {
            await RequireEstimateRead(access, token);
            return await prices.LookupEstimate(access, original, token);
        }, ct);
    }

    public Task<EstimateSheetPriceRunV2> CalculateAsync(Guid commandKey, EstimateSheetPriceCalculateV2 command, CancellationToken ct = default)
    {
        if (commandKey == Guid.Empty) throw Failure("EST_PRICE_COMMAND_KEY_REQUIRED", 400);
        var original = ValidateCommand(Freeze(command));
        return Retry(() => prices.WriteForEstimate(async (access, token) =>
        {
            await RequireEstimateRead(access, token);
            // 相同租户、估算命令键只有一个决定。先读取原件并复用普通读门，再判键异体。
            await prices.LockEstimateCommand(commandKey, token);
            var requestDigest = Digest(Intent(access.ActorId, original));
            var request = Encode(new { requestDigest });
            var recovered = await Load(access, commandKey, token);
            if (recovered is { } decided)
            {
                if (!Matches(decided.Entry, request)) throw Failure("KEY_REUSED_WITH_DIFFERENT_INTENT");
                return decided.Stored.Run;
            }

            var edit = await access.ActionAsync(Resource, "add", token);
            edit.RequirePriceWrite();
            edit.RequireAmountWrite();
            var adoptions = await prices.GuardEstimates(access, original.Materials, "CALCULATE", requestDigest, token);
            var tiers = Calculate(original.Materials, adoptions.Select(x => x.Price).ToArray());
            var run = new EstimateSheetPriceRunV2(commandKey, original.EstimateId, requestDigest, adoptions, tiers, clock.GetUtcNow());
            foreach (var line in adoptions)
                foreach (var source in line.Guards.Select(x => x.Source))
                    await store.Bind(commandKey, line.BindingId, access.ActorId, source, token);

            var originalResult = history.Protect(JsonSerializer.SerializeToUtf8Bytes(new StoredPriceRun(run, original),
                SheetPriceProfileCatalogV1.Wire));
            var priceIds = run.Materials.Select(x => x.Price.Original.Reference.PriceId).Distinct().ToArray();
            await journal.Store(Owner, Contract, commandKey, access.ActorId, request, originalResult, priceIds,
                new { access.ActorId, access.ReadScopeVersion, requestDigest, run.EstimateId, effect = "MATERIAL_COST_RUN" }, token);
            return run;
        }, ct), ct);
    }

    public Task<EstimateSheetPriceRunV2> RecoverAsync(Guid key, CancellationToken ct = default) =>
        prices.ReadForEstimate(async (access, token) =>
        {
            await RequireEstimateRead(access, token);
            var entry = await Load(access, key, token) ?? throw Missing();
            return entry.Stored.Run;
        }, ct);

    internal Task<IReadOnlyDictionary<Guid, long>> ObserveSourceChanges(Guid commandKey, CancellationToken ct = default) =>
        prices.ReadForEstimate<IReadOnlyDictionary<Guid, long>>(async (access, token) =>
        {
            await RequireEstimateRead(access, token);
            var entry = await Load(access, commandKey, token) ?? throw Missing();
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
            await RequireEstimateRead(access, token);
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

    private async Task<(Original Entry, StoredPriceRun Stored)?> Load(OperationsAccessV1 access, Guid key, CancellationToken ct)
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
        foreach (var (use, line) in stored.Run.Materials.Zip(stored.Command.Materials))
            await prices.RequireEstimateHistory(access, use, line.Lookup, ct);
        return (original, stored);
    }

    private static async Task RequireEstimateRead(OperationsAccessV1 access, CancellationToken ct)
    {
        var read = await access.SourceAsync(Resource, ct);
        read.RequirePriceRead();
        read.RequireAmountRead();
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
        if (!lines.Select(x => x.Lookup.Criteria.Material!.MaterialId).SequenceEqual(command.ExpectedMaterialIds.Order()) ||
            lines.Any(x => x.Lookup.LegalEntityKey != first.LegalEntityKey || x.Lookup.BaseCd != first.BaseCd ||
                x.Lookup.Criteria.CustomerBpId != first.Criteria.CustomerBpId || x.Lookup.Criteria.ProductReference != first.Criteria.ProductReference ||
                x.Lookup.Criteria.BasisDate != first.Criteria.BasisDate || x.Lookup.Criteria.Currency != first.Criteria.Currency ||
                x.Lookup.Criteria.OutputUnit != first.Criteria.OutputUnit ||
                !x.Lookup.Criteria.Quantities.SequenceEqual(first.Criteria.Quantities)))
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
