using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Wms;

public sealed partial class InboundReceiptProtocolV1
{
    private const string OwnerCall = "OWNER_CALL";
    private const string Grant = "GRANT";
    private const string StockPlan = "STOCK_PLAN";
    private const string Terminal = "TERMINAL";
    private const string CloseCall = "CLOSE_CALL";
    private readonly CP6Context db;
    private readonly OperationsOwnerV1 owner;
    private readonly IWmsSequenceService sequence;
    private readonly StockMovementService stock;
    private readonly InboundReceiptStoreV1 store;
    private readonly InboundReceiptSourceRegistryV1? sources;

    internal InboundReceiptProtocolV1(CP6Context db, OperationsOwnerV1 owner, IWmsSequenceService sequence,
        StockMovementService stock, InboundReceiptSourceRegistryV1? sources)
    {
        this.db = db;
        this.owner = owner;
        this.sequence = sequence;
        this.stock = stock;
        this.sources = sources;
        store = new(db);
    }

    private sealed record OriginalCall(FulfilmentRefV1 RequestRef, Guid OriginalKey, Guid CommandKey, string Phase, byte[] OriginalBody);
    private sealed record OriginalTerminal(string Status, Guid Command, string? ReceiptNo, ReturnStockResponseV1? Stock,
        FulfilmentRefV1? SourceClosure);

    public Task<InboundRequestDraftV1> RegisterProductionAsync(byte[] input, Guid command, CancellationToken ct)
    {
        var bytes = (byte[])input.Clone();
        var (request, digest) = Production(bytes);
        if (command != request.RequestKey) throw Error("IN_REQUEST_KEY_MISMATCH", 400);
        return Run(true, async (reader, token) =>
        {
            var prior = await store.ByKey(reader.ActorId, request.RequestKey, token);
            if (prior != null) return await Existing(prior, digest, reader, token);
            var writer = await reader.ActionAsync(OperationsOwnerV1.Receipt, "post", token);
            await RequirePlace(writer, request.Destination, token);
            var row = new InboundRequestRowV1(Guid.NewGuid(), await store.Environment(token), writer.ActorId,
                request.RequestKey, request.SourceKind, null, bytes, digest);
            if (!await store.Insert(row, token))
            {
                prior = await store.ByKey(reader.ActorId, request.RequestKey, token) ?? throw Hidden();
                return await Existing(prior, digest, reader, token);
            }
            writer.AtCommit(t => RequirePlace(writer, request.Destination, t));
            return Draft(row, null);
        }, ct);
    }

    public Task<InboundRequestDraftV1> ReadProductionAsync(Guid requestId, CancellationToken ct) =>
        Run(false, async (reader, token) =>
        {
            var row = await store.ById(requestId, token) ?? throw Hidden();
            if (row.SourceKind == "PURCHASE") throw Hidden();
            var facts = await Facts(row, token);
            await RequireRead(reader, row, Fact(facts, StockPlan)?.Read<InboundFrozenPlanV1>(), sources?.Find(row.SourceKind), token);
            return Draft(row, Fact(facts, OwnerCall)?.FactId);
        }, ct);

    public async Task<InboundOriginalResultV1> PrepareProductionAsync(Guid id, string? tag, Guid command, InboundProductionPrepareV1 input,
        CancellationToken ct)
    {
        var (pending, adapter) = await Run(true, async (reader, token) =>
        {
            var row = await store.ById(id, token) ?? throw Hidden();
            if (row.SourceKind == "PURCHASE") throw Hidden();
            var source = sources?.Find(row.SourceKind);
            await RequireRead(reader, row, Fact(await Facts(row, token), StockPlan)?.Read<InboundFrozenPlanV1>(), source, token);
            await store.HoldRequest(row.Id, token);
            var facts = await Facts(row, token);
            var work = Fact(facts, OwnerCall);
            await RequireRead(reader, row, Fact(facts, StockPlan)?.Read<InboundFrozenPlanV1>(), source, token);
            if (tag != EndpointTag(RequestRef(row)) || input.ExpectedVersion != "1" || input.ExpectedInputDigest != row.Digest)
                throw Error("IN_REQUEST_STALE", 412);
            if (command == Guid.Empty) throw Error("IN_REQUEST_KEY_MISMATCH", 400);
            if (work != null)
            {
                if (work.Read<OriginalCall>().CommandKey != command) throw Error("IN_REQUEST_CONFLICT", 409);
                return (await ReadOriginal(reader, row, facts, source, token), source);
            }
            var writer = await Writer(reader, token);
            var request = Production(row.Input).Input;
            await RequirePlace(writer, request.Destination, token);
            var workId = Guid.NewGuid();
            await store.Append(row.Id, OwnerCall, workId, new OriginalCall(RequestRef(row), row.RequestKey, command, "SOURCE_GRANT", row.Input), token);
            writer.AtCommit(t => RequirePlace(writer, request.Destination, t));
            return (Result(row, workId, "FENCED", null, null), source);
        }, ct);
        // 先提交原调用。专业 Owner 只按原键补证，未知时由同一 Work 恢复。
        if (pending.Status != "FENCED" || adapter == null) return pending;
        return await StockProfileExecutorV1.RetryPosting(
            () => Run(true, (access, token) => PrepareWithinOwnerAsync(access, id, adapter, token), ct), ct);
    }

    public Task<InboundOriginalResultV1> QueryAsync(Guid key, CancellationToken ct) =>
        Run(false, async (reader, token) =>
        {
            var row = await store.ByKey(reader.ActorId, key, token) ?? throw Hidden();
            return await ReadOriginal(reader, row, await Facts(row, token), sources?.Find(row.SourceKind), token);
        }, ct);

    public Task<InboundOriginalResultV1> ReadWorkAsync(Guid workId, CancellationToken ct) =>
        Run(false, async (reader, token) =>
        {
            var row = await store.ByWork(workId, await store.Capture(token), token) ?? throw Hidden();
            return await ReadOriginal(reader, row, await Facts(row, token), sources?.Find(row.SourceKind), token);
        }, ct);

    internal Task<InboundOriginalResultV1> QueryWithinOwnerAsync(OperationsAccessV1 parent, Guid request,
        IInboundReceiptSourceV1 source, CancellationToken ct) => WithReader(parent, async reader =>
    {
        var row = await store.ById(request, ct) ?? throw Hidden();
        return await ReadOriginal(reader, row, await Facts(row, ct), source, ct);
    }, ct);

    private async Task<InboundRequestDraftV1> Existing(InboundRequestRowV1 row, string digest, OperationsAccessV1 reader,
        CancellationToken ct)
    {
        var facts = await Facts(row, ct);
        await RequireRead(reader, row, Fact(facts, StockPlan)?.Read<InboundFrozenPlanV1>(), sources?.Find(row.SourceKind), ct);
        if (row.Digest != digest) throw Error("IN_REQUEST_CONFLICT", 409);
        return Draft(row, Fact(facts, OwnerCall)?.FactId);
    }

    private async Task<InboundReceiptFactV1[]> Facts(InboundRequestRowV1 row, CancellationToken ct) =>
        await store.Committed(row.Id, await store.Capture(ct), ct);

    private static InboundReceiptFactV1? Fact(InboundReceiptFactV1[] facts, string stage) =>
        facts.SingleOrDefault(f => f.Stage == stage);

    private static InboundRequestDraftV1 Draft(InboundRequestRowV1 row, Guid? work) =>
        new(RequestRef(row, work == null ? "1" : "2"), row.Digest, work == null ? "DRAFT" : "WORK_BOUND", work);

    private static InboundOriginalResultV1 Result(InboundRequestRowV1 row, Guid? work, string status,
        InboundFrozenPlanV1? plan, OriginalTerminal? result) =>
        new(status, row.RequestKey, RequestRef(row, work == null ? "1" : "2"), work, plan?.IntentRef,
            plan?.StockPlanRef, result?.ReceiptNo, result?.Stock);

    private async Task<InboundOriginalResultV1> ReadOriginal(OperationsAccessV1 reader, InboundRequestRowV1 row,
        InboundReceiptFactV1[] facts, IInboundReceiptSourceV1? source, CancellationToken ct)
    {
        var plan = Fact(facts, StockPlan)?.Read<InboundFrozenPlanV1>();
        await RequireRead(reader, row, plan, source, ct);
        var terminal = Fact(facts, Terminal)?.Read<OriginalTerminal>();
        if (terminal?.ReceiptNo is { } receipt)
        {
            await reader.RequireReceipt(receipt, ct);
            reader.AtCommit(t => reader.RequireReceipt(receipt, t));
        }
        if (terminal?.Stock is { } saved)
        {
            var current = await stock.ReadSourcePostingWithinOwnerAsync(reader, source!, plan!.StockPlanRef, ct);
            if (RmaFormalStoreV1.Digest(current) != RmaFormalStoreV1.Digest(saved))
                throw Hidden();
        }
        var work = Fact(facts, OwnerCall)?.FactId;
        var state = terminal?.Status ?? (plan != null || Fact(facts, CloseCall) != null ? "UNKNOWN" : work != null ? "FENCED" : "DRAFT");
        return Result(row, work, state, plan, terminal);
    }

    private async Task RequireRead(OperationsAccessV1 reader, InboundRequestRowV1 row, InboundFrozenPlanV1? plan,
        IInboundReceiptSourceV1? source, CancellationToken ct)
    {
        RequireAccess(reader);
        await Check(ct);
        reader.AtCommit(Check);

        async Task Check(CancellationToken token)
        {
            if (row.EnvironmentId != await store.Environment(token)) throw Hidden();
            if (row.SourceKind != "PURCHASE")
            {
                if (row.ActorId != reader.ActorId) throw Hidden();
                await RequirePlace(reader, Production(row.Input).Input.Destination, token);
            }
            if (row.SourceKind == "PURCHASE" || plan != null || source != null)
            {
                if (source?.SourceKind != row.SourceKind || !await source.CanReadRequestAsync(db, reader, row, token))
                    throw Hidden();
            }
        }
    }

    private async Task<(string Warehouse, string Location)> RequirePlace(OperationsAccessV1 access, ReturnStockPlaceV1 place,
        CancellationToken ct)
    {
        var location = await (from l in access.TransferLocations()
                              join w in db.Warehouses.AsNoTracking() on l.WarehouseCd equals w.WarehouseCd
                              where !w.IsDeleted && w.Id == place.WarehouseId && l.Id == place.LocationId
                              select new { l.WarehouseCd, l.LocationCd }).SingleOrDefaultAsync(ct) ?? throw Hidden();
        return (location.WarehouseCd, location.LocationCd);
    }

    private void RequireAccess(OperationsAccessV1 access)
    {
        store.RequireNative();
        if (!access.OwnsContext(db)) throw Error("NATIVE_QUANTITY_UOW_REQUIRED", 503);
    }

    private async Task<T> Run<T>(bool write, Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        try
        {
            return await owner.ExecuteAsync(OperationsOwnerV1.Receipt, "query", write, body, ct);
        }
        catch (OrderPriceCorrectionException ex) when (ReadHidden(ex))
        {
            throw Hidden();
        }
    }

    private async Task<T> WithReader<T>(OperationsAccessV1 parent, Func<OperationsAccessV1, Task<T>> body, CancellationToken ct)
    {
        RequireAccess(parent);
        try
        {
            return await body(await parent.ActionAsync(OperationsOwnerV1.Receipt, "query", ct));
        }
        catch (OrderPriceCorrectionException ex) when (ReadHidden(ex))
        {
            throw Hidden();
        }
    }

    private static bool ReadHidden(OrderPriceCorrectionException error) => error.Status == 404 ||
        error.Message is "ACTION_FORBIDDEN" or "OBJECT_FORBIDDEN" or "FIELD_READ_FORBIDDEN";
}
