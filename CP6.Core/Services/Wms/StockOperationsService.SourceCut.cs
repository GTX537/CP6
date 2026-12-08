using System.Text;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Core.Services.Wms;

public sealed partial class StockOperationsService : IStockSourceCutReaderV1
{
    public async Task<StockSourcePageV1> CaptureSourceCutAsync(StockSourceCutRequestV1 request,
        CancellationToken ct = default)
    {
        // 冻结调用方数组。同一原键的重试在库存 Owner 门内读取原捕获，不重复执行。
        var requestCopy = request with { PoolIds = request.PoolIds?.ToArray() ?? [] };
        try
        {
            return await StockProfileExecutorV1.RetryPosting(async () =>
            {
                try
                {
                    return await ReadSourceAsync((access, token) => CaptureStockSourceWithinOwnerAsync(access, requestCopy, token,
                        allowUnexplainedBook: true), ct);
                }
                catch (OrderPriceCorrectionException error) when (error.GetBaseException() is
                    PostgresException { SqlState: "40001" or "40P01" })
                {
                    throw new StockProfileExecutorV1.PostingConflict(error);
                }
            }, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status == 503 && error.Message != "TECHNICAL_RETRY")
        {
            // 捕获事务回包未明时，先查原键。查不到的结果仍未明，调用方继续持有该键。
            var anchor = requestCopy.PoolIds.Order().FirstOrDefault();
            try
            {
                return await ReadSourceAsync(async (access, token) =>
                {
                    var normalized = requestCopy with { PoolIds = requestCopy.PoolIds.Order().ToArray() };
                    var stored = await LoadSourceCut(access, normalized.CutId, anchor, token);
                    return await Replay(access, normalized, stored, token);
                }, ct);
            }
            catch (OrderPriceCorrectionException recovery) when (recovery.Status is 404 or 503)
            {
                throw new OrderPriceCorrectionException("STOCK_SOURCE_CUT_UNKNOWN", 503, error);
            }
        }
    }

    public Task<StockSourcePageV1> ReadSourceCutAsync(Guid cutId, Guid anchorPoolId, Guid? cursor = null,
        CancellationToken ct = default) =>
        ReadSourceAsync(async (access, token) =>
        {
            var capture = await LoadSourceCut(access, cutId, anchorPoolId, token);
            await RequireDisclosure(access, capture, token);
            return capture.Page(cursor);
        }, ct);

    public Task<string> ExportSourceCutAsync(Guid cutId, Guid anchorPoolId, CancellationToken ct = default) =>
        ReadSourceAsync(async (access, token) =>
        {
            var capture = await LoadSourceCut(access, cutId, anchorPoolId, token);
            await RequireDisclosure(access, capture, token);
            var csv = new StringBuilder("仓库,库位,商品,批次,货主类型,货主,单位,账面实物量,实存占用量,账面覆盖,新预留可用量,状态\r\n");
            foreach (var fact in capture.Facts.Where(f => f.Pool is not null))
            {
                var pool = fact.Pool!;
                csv.AppendJoin(',', new[] { pool.Warehouse, pool.Location, pool.Product, pool.Lot,
                    pool.OwnerType, pool.OwnerCode, pool.BaseUnit }.Select(CsvText));
                csv.Append(',').Append(pool.BookPhysical).Append(',').Append(pool.BookAllocated).Append(',').Append(pool.BookCoverage).Append(',')
                    .Append(pool.Availability.FreeForNewClaim).Append(',').Append(pool.Availability.Status).Append("\r\n");
            }
            return csv.ToString();
        }, ct);

    public Task<StockSourcePageV1> ReadExactSourceCutAsync(Guid cutId, Guid anchorPoolId, StockSourcePoolFrontierV1[] vector,
        Guid? cursor = null, CancellationToken ct = default)
    {
        var requested = vector.ToArray();
        return ReadSourceAsync(async (access, token) =>
        {
            var capture = await LoadSourceCut(access, cutId, anchorPoolId, token);
            await RequireDisclosure(access, capture, token);
            if (!capture.Manifest.NativeFrontier.SequenceEqual(requested.OrderBy(row => row.PoolId)))
                throw new OrderPriceCorrectionException("INCONSISTENT_CUT", 409);
            return capture.Page(cursor);
        }, ct);
    }

    private static string CsvText(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";
        // 按查看文件防止表格公式解释。保留数据库原值、空格、引号和换行。
        var first = value.AsSpan().TrimStart();
        if (value[0] is '\t' or '\r' or '\n' ||
            !first.IsEmpty && first[0] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠')
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    internal async Task<StockSourcePageV1> CaptureStockSourceWithinOwnerAsync(OperationsAccessV1 access,
        StockSourceCutRequestV1 request, CancellationToken ct, bool allowUnexplainedBook = false)
    {
        RequireNativeSource(access);
        var ids = request.PoolIds.Distinct().Order().ToArray();
        if (ids.Length is 0 or > 200 || ids.Contains(Guid.Empty)) throw StockBirthDisclosureV1.Hidden();
        await RequirePools(access, ids, ct);
        if (request.CutId == Guid.Empty || request.PageSize is < 1 or > 200 || request.PoolIds.Length != ids.Length ||
            request.PreviousCutId == request.CutId || !ValidEvaluation(request) || !ValidUse(request.RequestedUse))
            throw new OrderPriceCorrectionException("STOCK_SOURCE_QUERY_INVALID", 400);
        request = request with { PoolIds = ids };
        var store = new StockSourceCutStoreV1(db, access.ActorId);
        var original = await store.Read(request.CutId, ct);
        if (original is not null) return await Replay(access, request, original, ct);
        await RequireRequestedUse(access, request.RequestedUse, ids, ct);

        if (request.PreviousCutId is { } previousId)
        {
            var previous = await store.Read(previousId, ct) ?? throw StockBirthDisclosureV1.Hidden();
            await RequireDisclosure(access, previous, ct);
            if (!SameQuestion(previous.Manifest, request)) throw StockBirthDisclosureV1.Hidden();
        }

        var (cut, pools) = await StockCommittedCutV1.CapturePools(db, access.InventoryStocks(), ids, ct,
            includeHistory: request.Evaluation == "CURRENT");
        if (cut is null || pools.Length != ids.Length) throw StockBirthDisclosureV1.Hidden();
        var dataset = await StockSourceFactsV1.Read(db, access, cut, pools, request, restrictions as IStockRestrictionCutSourceV1,
            allowUnexplainedBook, ct);
        var coverage = dataset.Gap is null ? "COMPLETE" : "UNKNOWN";
        var manifest = new StockSourceManifestV1(request.CutId, ids[0], ids, request.PreviousCutId, request.RequestedUse,
            request.Evaluation, request.EffectiveAt, StockSourcePageV1.Schema, StockSourcePageV1.DigestDomain, pools[0].ObservedAt, dataset.Frontier,
            coverage, dataset.Gap, dataset.Facts.Length, request.PageSize, "");
        manifest = manifest with { ContentDigest = StockSourcePageV1.Content(manifest, dataset.Facts) };
        var cursorCount = Math.Max(0, (dataset.Facts.Length - 1) / request.PageSize);
        var capture = new StockSourceCutStoreV1.Capture(manifest, Enumerable.Range(0, cursorCount).Select(_ => Guid.NewGuid()).ToArray(),
            dataset.Facts, dataset.DisclosurePools, dataset.DisclosureMovements, dataset.DisclosureSources,
            dataset.Facts.Any(f => f.Movement?.UnitPrice is not null));

        await RequireDisclosure(access, capture, ct);
        if (await store.Insert(capture, cut, ct) == 1) return capture.Page(null);

        original = await store.Read(request.CutId, ct);
        return original is not null ? await Replay(access, request, original, ct)
            : throw new OrderPriceCorrectionException("STOCK_SOURCE_CUT_UNKNOWN", 503);
    }

    private void RequireNativeSource(OperationsAccessV1 access)
    {
        if (!access.OwnsContext(db) || db.CurrentTenantId == Guid.Empty || !db.Database.IsNpgsql() ||
            db.Database.CurrentTransaction is null)
            throw new OrderPriceCorrectionException("STOCK_SOURCE_CUT_UNAVAILABLE", 503);
    }

    private async Task<StockSourceCutStoreV1.Capture> LoadSourceCut(OperationsAccessV1 access, Guid cutId,
        Guid anchorPoolId, CancellationToken ct)
    {
        await RequirePools(access, [anchorPoolId], ct);
        RequireNativeSource(access);
        var capture = await new StockSourceCutStoreV1(db, access.ActorId).Read(cutId, ct);
        return capture is not null && capture.Manifest.AnchorPoolId == anchorPoolId ? capture
            : throw StockBirthDisclosureV1.Hidden();
    }

    private async Task<StockSourcePageV1> Replay(OperationsAccessV1 access, StockSourceCutRequestV1 request,
        StockSourceCutStoreV1.Capture capture, CancellationToken ct)
    {
        await RequireDisclosure(access, capture, ct);
        if (!SameQuestion(capture.Manifest, request) || capture.Manifest.PageSize != request.PageSize ||
            capture.Manifest.PreviousCutId != request.PreviousCutId)
            throw new OrderPriceCorrectionException("STOCK_SOURCE_CUT_CONFLICT", 409);
        return capture.Page(null);
    }

    private async Task RequireDisclosure(OperationsAccessV1 access, StockSourceCutStoreV1.Capture capture,
        CancellationToken ct)
    {
        async Task Check(CancellationToken token)
        {
            await RequirePools(access, capture.DisclosurePools, token);
            await RequireRequestedUse(access, capture.Manifest.RequestedUse, capture.Manifest.PoolIds, token);
            if (capture.IncludesPrices && !access.PriceReadable ||
                await access.InventoryTransactions().CountAsync(t => capture.DisclosureMovements.Contains(t.Id), token) !=
                    capture.DisclosureMovements.Length)
                throw StockBirthDisclosureV1.Hidden();
            foreach (var head in capture.DisclosureSources)
            {
                if (restrictions is not IStockRestrictionCutSourceV1 provider ||
                    !await provider.CanDiscloseAsync(db, access, head, token))
                    throw StockBirthDisclosureV1.Hidden();
            }
        }
        await Check(ct);
        access.AtCommit(Check);
    }

    private async Task RequireRequestedUse(OperationsAccessV1 access, StockRequestedUseV1? use, Guid[] pools,
        CancellationToken ct)
    {
        if (use is not null && (restrictions is not IStockRestrictionCutSourceV1 provider ||
            !await provider.CanUseAsync(db, access, use, pools, ct)))
            throw StockBirthDisclosureV1.Hidden();
    }

    private static async Task RequirePools(OperationsAccessV1 access, Guid[] pools, CancellationToken ct)
    {
        if (await access.InventoryStocks().CountAsync(s => pools.Contains(s.Id), ct) != pools.Length)
            throw StockBirthDisclosureV1.Hidden();
    }

    private async Task<T> ReadSourceAsync<T>(
        Func<OperationsAccessV1, CancellationToken, Task<T>> read, CancellationToken ct) where T : class
    {
        try
        {
            return await ReadAsync<T>(async (access, token) => await read(access, token), ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw StockBirthDisclosureV1.Hidden();
        }
    }

    private static bool SameQuestion(StockSourceManifestV1 previous, StockSourceCutRequestV1 request) =>
        previous.PoolIds.SequenceEqual(request.PoolIds) && previous.RequestedUse == request.RequestedUse &&
        previous.Evaluation == request.Evaluation && previous.EffectiveAt == request.EffectiveAt;

    private static bool ValidEvaluation(StockSourceCutRequestV1 request) => request.Evaluation switch
    {
        "CURRENT" => request.EffectiveAt is null,
        "PLANNED" or "EFFECTIVE_RESTATED" => request.EffectiveAt.HasValue && request.RequestedUse is not null,
        _ => false
    };

    private static bool ValidUse(StockRequestedUseV1? use) =>
        use is null || use.Action is ("RESERVE" or "ALLOCATE" or "PICK" or "SHIP" or "CONSUME" or "MOVE" or "RECEIVE" or "RETURN" or "ADJUST" or "CORRECT") &&
        use.PurposeRef is { } purpose && Key(purpose.Id, 100) && Key(purpose.Version, 64) &&
        ValidRef(use.DemandRef) && ValidRef(use.TechnicalRequirementRef);

    private static bool ValidRef(FulfilmentRefV1? reference) => reference is null ||
        Key(reference.Owner, 64) && Key(reference.Id, 160) && Key(reference.Version, 100) &&
        reference.Digest is { Length: 64 } digest && digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool Key(string? text, int maximum) => !string.IsNullOrWhiteSpace(text) && text.Length <= maximum;
}
