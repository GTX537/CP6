using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Wms;

public sealed partial class InboundReceiptProtocolV1
{
    // 采购调用方提供准确的原始信封和普通读取门。GR Operation 在租户内只有一个 IN 根。
    internal Task<FulfilmentRefV1> RegisterPurchaseWithinOwnerAsync(OperationsAccessV1 parent, Guid grOperation, Guid originalKey,
        byte[] originalBytes, IInboundReceiptSourceV1 source, CancellationToken ct) => WithReader(parent, async reader =>
    {
        if (grOperation == Guid.Empty || originalKey == Guid.Empty || source.SourceKind != "PURCHASE" ||
            source.Producer != "PUR_GR" || originalBytes.Length is 0 or > MaxPurchaseBytes)
            throw Error("IN_REQUEST_INVALID", 400);
        var bytes = (byte[])originalBytes.Clone();
        string digest;
        try
        {
            using var document = JsonDocument.Parse(bytes);
            _ = PurchaseOriginal(document.RootElement, grOperation);
            digest = Hash(new { schema = "IN-PURCHASE-REQUEST-1", input = document.RootElement });
        }
        catch (JsonException)
        {
            throw Error("IN_REQUEST_INVALID", 400);
        }

        var old = await store.ByPurchase(grOperation, ct);
        if (old != null) return await Replay(old);
        var writer = await Writer(reader, ct);
        var row = new InboundRequestRowV1(Guid.NewGuid(), await store.Environment(ct), writer.ActorId, originalKey,
            "PURCHASE", grOperation, bytes, digest);
        await RequireRead(reader, row, null, source, ct);
        if (!await store.Insert(row, ct))
            return await Replay(await store.ByPurchase(grOperation, ct) ?? throw Hidden());
        await store.Append(row.Id, OwnerCall, Guid.NewGuid(), new OriginalCall(RequestRef(row), originalKey, originalKey, "SOURCE_GRANT", bytes), ct);
        return RequestRef(row);

        async Task<FulfilmentRefV1> Replay(InboundRequestRowV1 existing)
        {
            await RequireRead(reader, existing, null, source, ct);
            if (existing.Digest != digest) throw Error("IN_REQUEST_CONFLICT", 409);
            return RequestRef(existing);
        }
    }, ct);

    internal Task<InboundOriginalResultV1> PrepareWithinOwnerAsync(OperationsAccessV1 parent, Guid requestId,
        IInboundReceiptSourceV1 source, CancellationToken ct) => WithReader(parent, async reader =>
    {
        var row = await store.ById(requestId, ct) ?? throw Hidden();
        await RequireRead(reader, row, null, source, ct);
        var facts = await Facts(row, ct);
        if (Fact(facts, StockPlan) != null || Fact(facts, Terminal) != null)
            return await ReadOriginal(reader, row, facts, source, ct);
        var work = Fact(facts, OwnerCall);
        if (work == null || Fact(facts, CloseCall) != null)
            return Result(row, work?.FactId, "UNKNOWN", null, null);
        var writer = await Writer(reader, ct);
        var grant = await source.ReadCommittedGrantAsync(db, writer, row, ct);
        if (grant == null || !CompleteGrant(grant)) return Result(row, work.FactId, "FENCED", null, null);
        var plan = await Freeze(row, source, writer, grant, ct);
        await Precollect(source, writer, grant.Stock, ct);
        var current = await source.HoldCurrentAsync(db, writer, plan.StockPlanRef, ct);
        if (current == null) return Result(row, work.FactId, "FENCED", null, null);
        RequireFrozenStockPlan(row, plan, source, writer, current);
        await HoldLocal(row, plan, ct);
        var cut = await store.Capture(ct);
        facts = await store.Committed(row.Id, cut, ct);
        if (Fact(facts, StockPlan) != null || Fact(facts, Terminal) != null)
            return await ReadOriginal(reader, row, facts, source, ct);
        if (Fact(facts, CloseCall) != null || await store.HasStaged(row.Id, StockPlan, ct) ||
            await store.HasStaged(row.Id, CloseCall, ct))
            return Result(row, work.FactId, "UNKNOWN", null, null);
        foreach (var range in plan.Ranges) await store.BindRange(row, range, cut, ct);
        await store.Append(row.Id, Grant, Guid.NewGuid(), new { grant.OriginalGrant, grant.RequestRef, plan.Ranges }, ct);
        await store.Append(row.Id, StockPlan, Guid.Parse(plan.IntentRef.Id), plan, ct);
        return Result(row, work.FactId, "READY", plan, null);
    }, ct);

    internal Task<InboundOriginalResultV1> ExecuteAsync(Guid requestId, IInboundReceiptSourceV1 source, CancellationToken ct) =>
        StockProfileExecutorV1.RetryPosting(
            () => Run(true, (access, token) => CommitWithinOwnerAsync(access, requestId, source, token), ct), ct);

    internal Task<InboundOriginalResultV1> CommitWithinOwnerAsync(OperationsAccessV1 parent, Guid requestId,
        IInboundReceiptSourceV1 source, CancellationToken ct) => WithReader(parent, async reader =>
    {
        var row = await store.ById(requestId, ct) ?? throw Hidden();
        var facts = await Facts(row, ct);
        var original = await ReadOriginal(reader, row, facts, source, ct);
        if (Fact(facts, Terminal) != null) return original;
        var plan = Fact(facts, StockPlan)?.Read<InboundFrozenPlanV1>();
        if (plan == null || Fact(facts, CloseCall) != null) return original;
        var writer = await Writer(reader, ct);
        var stockPlan = await RequireStockPlan(row, plan, source, reader, ct);
        await Precollect(source, reader, stockPlan, ct);
        var stockWriter = await writer.ActionAsync(OperationsOwnerV1.Stock, "edit", ct);
        var held = await source.HoldCurrentAsync(db, stockWriter, plan.StockPlanRef, ct)
            ?? throw Error("IN_SOURCE_NOT_CURRENT", 409);
        RequireFrozenStockPlan(row, plan, source, stockWriter, held);
        await HoldLocal(row, plan, ct);
        facts = await Facts(row, ct);
        if (Fact(facts, Terminal) != null) return await ReadOriginal(reader, row, facts, source, ct);
        if (Fact(facts, CloseCall) != null || await store.HasStaged(row.Id, Terminal, ct) ||
            await store.HasStaged(row.Id, CloseCall, ct))
            return Result(row, original.WorkId, "UNKNOWN", plan, null);
        var command = original.WorkId ?? throw Error("IN_ORIGINAL_INVALID", 503);
        // 唯一库存写入口。原库存终态若已存在，本次只核原结果和补 IN 关系。
        var stockResult = await stock.PostSourceWithinOwnerAsync(writer,
            new HeldStockSource(source, held), plan.StockPlanRef, command, ct);
        if (stockResult.Status is not ("SUCCEEDED" or "REJECTED"))
            throw Error("IN_STOCK_RESULT_UNPROVEN", 503);
        var receiptNo = stockResult.Status == "SUCCEEDED"
            ? await WriteReceipt(row, plan, writer, stockResult, ct) : null;
        var terminal = new OriginalTerminal(receiptNo == null ? "REJECTED" : "POSTED", command, receiptNo, stockResult, null);
        await store.Append(row.Id, Terminal, Guid.NewGuid(), terminal, ct);
        return Result(row, command, terminal.Status, plan, terminal);
    }, ct);

    internal Task<InboundOriginalResultV1> StartCloseWithinOwnerAsync(OperationsAccessV1 parent, Guid requestId,
        Guid closeKey, byte[] originalBody, IInboundReceiptSourceV1 source, CancellationToken ct) => WithReader(parent, async reader =>
    {
        if (closeKey == Guid.Empty || originalBody.Length is 0 or > MaxProductionBytes) throw Error("IN_CLOSE_INVALID", 400);
        var row = await store.ById(requestId, ct) ?? throw Hidden();
        var facts = await Facts(row, ct);
        var current = await ReadOriginal(reader, row, facts, source, ct);
        if (Fact(facts, Terminal) != null) return current;
        _ = await Writer(reader, ct);
        await store.HoldRequest(row.Id, ct);
        facts = await Facts(row, ct);
        if (Fact(facts, Terminal) != null) return await ReadOriginal(reader, row, facts, source, ct);
        if (Fact(facts, CloseCall) is { } existing)
        {
            var call = existing.Read<OriginalCall>();
            if (call.OriginalKey != closeKey || !call.OriginalBody.AsSpan().SequenceEqual(originalBody))
                throw Error("IN_CLOSE_CONFLICT", 409);
        }
        else if (!await store.HasStaged(row.Id, CloseCall, ct))
        {
            await store.Append(row.Id, CloseCall, Guid.NewGuid(), new OriginalCall(RequestRef(row), closeKey, closeKey, "CLOSE", originalBody), ct);
        }
        return current with { Status = "UNKNOWN" };
    }, ct);

    internal Task<InboundOriginalResultV1> SealWithinOwnerAsync(OperationsAccessV1 parent, Guid requestId, Guid closeKey,
        FulfilmentRefV1? sourceClosure, IInboundReceiptSourceV1 source, CancellationToken ct) => WithReader(parent, async reader =>
    {
        var row = await store.ById(requestId, ct) ?? throw Hidden();
        var facts = await Facts(row, ct);
        var current = await ReadOriginal(reader, row, facts, source, ct);
        if (Fact(facts, Terminal) != null) return current;
        var close = Fact(facts, CloseCall)?.Read<OriginalCall>();
        if (close == null) return current with { Status = "UNKNOWN" };
        if (close.OriginalKey != closeKey) throw Error("IN_CLOSE_CONFLICT", 409);
        var writer = await Writer(reader, ct);
        var plan = Fact(facts, StockPlan)?.Read<InboundFrozenPlanV1>();
        ReturnStockResponseV1? stockResult = null;
        if (plan == null)
        {
            // 仅来源共同门能给出未签发证明。空查询和未明发送保留保护。
            var decision = await source.HoldBeforeGrantClosureAsync(db, writer, row, closeKey, ct);
            if (!Reference(decision)) return current with { Status = "UNKNOWN" };
            sourceClosure = decision;
            await store.HoldRequest(row.Id, ct);
            facts = await Facts(row, ct);
            if (Fact(facts, StockPlan) != null || await store.HasStaged(row.Id, StockPlan, ct))
                return current with { Status = "UNKNOWN" };
        }
        else
        {
            if (!Reference(sourceClosure)) return current with { Status = "UNKNOWN" };
            var stockPlan = await RequireStockPlan(row, plan, source, reader, ct);
            await Precollect(source, reader, stockPlan, ct);
            var stockWriter = await writer.ActionAsync(OperationsOwnerV1.Stock, "operation.seal", ct);
            var closure = await source.HoldClosureAsync(db, stockWriter, plan.StockPlanRef, sourceClosure!, ct);
            if (closure?.FutureEffectsExcluded != true || closure.Decision != sourceClosure)
                return current with { Status = "UNKNOWN" };
            RequireFrozenStockPlan(row, plan, source, stockWriter, closure.Plan);
            await HoldLocal(row, plan, ct);
            facts = await Facts(row, ct);
            if (Fact(facts, Terminal) != null) return await ReadOriginal(reader, row, facts, source, ct);
            if (await store.HasStaged(row.Id, Terminal, ct)) return current with { Status = "UNKNOWN" };
            stockResult = await stock.SealSourceWithinOwnerAsync(writer,
                new HeldStockSource(source, closure.Plan, closure), plan.StockPlanRef, closeKey, sourceClosure!, ct);
            if (stockResult.Status is not ("SEALED_NO_EFFECT" or "SUCCEEDED"))
                throw Error("IN_STOCK_RESULT_UNPROVEN", 503);
        }
        if (Fact(facts, Terminal) != null) return await ReadOriginal(reader, row, facts, source, ct);
        if (await store.HasStaged(row.Id, Terminal, ct)) return current with { Status = "UNKNOWN" };
        var receipt = stockResult?.Status == "SUCCEEDED" ? await WriteReceipt(row, plan!, writer, stockResult, ct) : null;
        var terminal = new OriginalTerminal(receipt == null ? "SEALED_NO_EFFECT" : "POSTED",
            stockResult?.Locator.CommandKey ?? closeKey, receipt, stockResult, receipt == null ? sourceClosure : null);
        await store.Append(row.Id, Terminal, Guid.NewGuid(), terminal, ct);
        return Result(row, current.WorkId, terminal.Status, plan, terminal);
    }, ct);

    private async Task<OperationsAccessV1> Writer(OperationsAccessV1 reader, CancellationToken ct)
    {
        if (!reader.HoldsWriteFence) throw Error("NATIVE_QUANTITY_UOW_REQUIRED", 503);
        return await reader.ActionAsync(OperationsOwnerV1.Receipt, "post", ct);
    }

    private static bool CompleteGrant(InboundGrantV1 grant) => Reference(grant.OriginalGrant) &&
        grant.Ranges is { Length: > 0 } && grant.Stock?.Manifest?.Parts is { Length: > 0 } &&
        grant.Stock.Lines is { Length: > 0 } && grant.Ranges.All(r => Reference(r.Grant) && Reference(r.Source)) &&
        grant.Stock.Lines.All(l => l.Places is { Length: > 0 } && l.Dimensions?.Lot is { } lot &&
            (lot.Kind != "NOT_TRACKED" || Reference(lot.PolicyRef)));

    private async Task<InboundFrozenPlanV1> Freeze(InboundRequestRowV1 row, IInboundReceiptSourceV1 source,
        OperationsAccessV1 access, InboundGrantV1 grant, CancellationToken ct)
    {
        var authority = grant.Stock;
        var manifest = authority.Manifest;
        if (grant.RequestRef != RequestRef(row) || !Reference(grant.OriginalGrant) || authority.Scope.Tenant != db.CurrentTenantId ||
            authority.Scope.Environment != row.EnvironmentId || authority.Intent.Id == Guid.Empty ||
            manifest.PostingKind != "RECEIPT" || manifest.Parent.Producer != source.Producer ||
            grant.WorkOrderNo != null && (row.SourceKind == "PURCHASE" || !Text(grant.WorkOrderNo, 20)) ||
            grant.Ranges.Length is 0 or > 200 || grant.Ranges.Length != manifest.Parts.Length ||
            grant.Ranges.DistinctBy(r => r.LineKey).Count() != grant.Ranges.Length)
            throw Error("IN_SOURCE_BINDING_MISMATCH", 409);
        var rangeKeys = grant.Ranges.ToDictionary(r => r.LineKey, StringComparer.Ordinal);
        if (row.GrOperationId is { } operation)
        {
            using var original = JsonDocument.Parse(row.Input);
            var (grHash, originalManifest, originalPosting) = PurchaseOriginal(original.RootElement, operation);
            if (authority.Scope.Mode != "REAL" || source.Producer != "PUR_GR" || grant.GrIntentHash != grHash ||
                Hash(originalManifest) != Hash(manifest) || Hash(originalPosting) != Hash(authority.Request))
                throw Error("IN_SOURCE_BINDING_MISMATCH", 409);
        }
        else
        {
            var request = Production(row.Input).Input;
            if (source.Producer != "MES_OUTPUT" || grant.GrIntentHash != null || grant.Ranges.Length != 1 ||
                !Guid.TryParse(manifest.Parent.DocumentId, out var output) || output != Guid.Parse(request.OutputRef.Id) ||
                manifest.Parent.LineId != request.OutputLineKey || manifest.Parent.SourceVersion != request.OutputRef.Version ||
                manifest.OccurredAt != request.OccurredAt || !SameReference(grant.Ranges[0].Source, request.OutputRef) ||
                grant.Ranges[0].SourceLineKey != request.OutputLineKey)
                throw Error("IN_SOURCE_BINDING_MISMATCH", 409);
            var range = grant.Ranges[0].Range;
            var supplied = manifest.Parts[0];
            var line = authority.Request.Data.GetProperty("lines")[0].Deserialize<ReturnStockReceiptLineV1>(WireOptions);
            if (Quantity(range.From) != Quantity(request.SourceRange.From) || Quantity(range.To) != Quantity(request.SourceRange.To) ||
                supplied.InputUomRef != request.InputUom || Quantity(supplied.InputQuantity) != Quantity(request.InputQty) ||
                line?.Destination != request.Destination || line.SourceUse.ConversionRef != request.ConversionRef ||
                line.Dimensions.SiteId != request.SiteId)
                throw Error("IN_SOURCE_BINDING_MISMATCH", 409);
        }
        foreach (var part in manifest.Parts)
        {
            if (!rangeKeys.TryGetValue(part.ClientLineKey, out var range) || !Reference(range.Grant) || !Reference(range.Source) ||
                range.Leaf != part.Occurrence || Quantity(range.Range.From) >= Quantity(range.Range.To) ||
                Quantity(range.Range.To) > Quantity(range.Ceiling))
                throw Error("IN_SOURCE_BINDING_MISMATCH", 409);
        }
        foreach (var destination in authority.Request.Data.GetProperty("lines").EnumerateArray()
                     .Select(l => l.GetProperty("destination").Deserialize<ReturnStockPlaceV1>(WireOptions)!).Distinct())
            await RequirePlace(access, destination, ct);
        var cut = StockPostingProviderV1.Validate(db, access, source, authority.Intent, authority);
        var ranges = grant.Ranges.OrderBy(r => r.LineKey, StringComparer.Ordinal).ToArray();
        var idText = Guid.NewGuid().ToString("D");
        var canonicalManifest = manifest with { Parts = manifest.Parts.OrderBy(p => p.ClientLineKey, StringComparer.Ordinal).ToArray() };
        var digest = Hash(new { schema = "IN-INTENT-1", intent = new { kind = row.SourceKind, sourceRequestRef = RequestRef(row),
            sourceOwnerRef = grant.OriginalGrant, manifest = canonicalManifest, ranges, grIntentHash = grant.GrIntentHash, grant.WorkOrderNo } });
        return new(new(Owner, idText, "1", digest), grant.OriginalGrant, grant.GrIntentHash,
            cut.BusinessDigest, authority.Intent, manifest, authority.Request, ranges, grant.WorkOrderNo);
    }

    private static (string IntentHash, ReturnStockManifestV1 Manifest, ReturnStockPlanRequestV1 Posting) PurchaseOriginal(
        JsonElement document, Guid operation)
    {
        if (document.ValueKind != JsonValueKind.Object || !document.TryGetProperty("mode", out var mode) ||
            mode.ValueKind != JsonValueKind.String || mode.GetString() != "REAL" ||
            !document.TryGetProperty("intent", out var intent) || intent.ValueKind != JsonValueKind.Object ||
            (document.TryGetProperty("simulation", out var simulated) && simulated.ValueKind != JsonValueKind.False) ||
            (intent.TryGetProperty("simulation", out simulated) && simulated.ValueKind != JsonValueKind.False))
            throw Error("IN_PURCHASE_ADAPTER_FENCED", 503);
        if (!intent.TryGetProperty("operationId", out var ownerId) || ownerId.ValueKind != JsonValueKind.String ||
            !ownerId.TryGetGuid(out var originalId) || originalId != operation ||
            !intent.TryGetProperty("intentHash", out var hash) || hash.ValueKind != JsonValueKind.String ||
            !Digest(hash.GetString()) || !Identifier("poId") || !Identifier("poRevisionId") || !Identifier("permitId") ||
            !intent.TryGetProperty("source", out var parent) || !intent.TryGetProperty("manifest", out var originalManifest) ||
            !intent.TryGetProperty("posting", out var originalPosting) || !intent.TryGetProperty("manifestRef", out var manifestRef))
            throw Error("IN_SOURCE_BINDING_MISMATCH", 409);
        var manifest = originalManifest.Deserialize<ReturnStockManifestV1>(WireOptions);
        var posting = originalPosting.Deserialize<ReturnStockPlanRequestV1>(WireOptions);
        if (manifest == null || posting == null || manifest.Parent != parent.Deserialize<ReturnStockWireSourceV1>(WireOptions) ||
            posting.Source != manifest.Parent || posting.ExecutionManifestRef != manifestRef.Deserialize<FulfilmentRefV1>(WireOptions) ||
            manifest.Parent.SourceKind != "PURCHASE_RECEIPT" || manifest.Parent.LineId != "BATCH" ||
            !PurchaseSource(manifest.Parent, $"GR/{operation:D}/RECEIVE") ||
            manifest.Parts.Any(part => !PurchaseSource(part.Source, $"GR/{operation:D}/LINE/{part.Source.LineId}") ||
                part.Occurrence.Producer != "PUR_GR"))
            throw Error("IN_SOURCE_BINDING_MISMATCH", 409);
        return (hash.GetString()!, manifest, posting);

        bool Identifier(string key) => intent.TryGetProperty(key, out var part) && part.ValueKind == JsonValueKind.String &&
            part.TryGetGuid(out var id) && id != Guid.Empty;

        bool PurchaseSource(ReturnStockWireSourceV1 source, string expectedKey) =>
            source.Producer == "PUR_GR" && source.SourceKind == "PURCHASE_RECEIPT" && source.ExecutionKey == expectedKey &&
            Guid.TryParse(source.DocumentId, out var sameOperation) && sameOperation == operation;
    }

    private async Task<StockPostingAuthorityV1> RequireStockPlan(InboundRequestRowV1 row, InboundFrozenPlanV1 plan,
        IInboundReceiptSourceV1 source, OperationsAccessV1 access, CancellationToken ct)
    {
        var authority = await source.ReadPlanAsync(db, access, plan.StockPlanRef, ct) ?? throw Hidden();
        RequireFrozenStockPlan(row, plan, source, access, authority);
        return authority;
    }

    private void RequireFrozenStockPlan(InboundRequestRowV1 row, InboundFrozenPlanV1 plan, IInboundReceiptSourceV1 source,
        OperationsAccessV1 access, StockPostingAuthorityV1 authority)
    {
        var cut = StockPostingProviderV1.Validate(db, access, source, plan.StockPlanRef, authority);
        if (authority.Scope.Environment != row.EnvironmentId || cut.BusinessDigest != plan.StockEffectDigest ||
            Hash(authority.Manifest) != Hash(plan.Manifest) || Hash(authority.Request) != Hash(plan.StockRequest))
            throw Error("IN_STOCK_PLAN_CONFLICT", 409);
    }

    private Task Precollect(IInboundReceiptSourceV1 source, OperationsAccessV1 access, StockPostingAuthorityV1 authority, CancellationToken ct)
    {
        var cut = StockPostingProviderV1.Validate(db, access, source, authority.Intent, authority);
        return StockPostingSourceLedgerV1.Precollect(db, [cut], ct);
    }

    private async Task HoldLocal(InboundRequestRowV1 row, InboundFrozenPlanV1 plan, CancellationToken ct)
    {
        // 库存 Canonical／叶和专业来源持门后，才取得 IN 自有的份额和请求根。
        await store.HoldSources(plan.Ranges.Select(r => SourceKey(row.EnvironmentId, row.SourceKind == "PURCHASE" ? "PURCHASE" : "OUTPUT", r)).ToArray(), ct);
        await store.HoldRequest(row.Id, ct);
    }

    private sealed class HeldStockSource(IInboundReceiptSourceV1 source, StockPostingAuthorityV1 held,
        StockSourceClosureV1? closure = null) : IStockQuantitySourceV1
    {
        public string Producer => source.Producer;

        public Task<StockPostingAuthorityV1?> ReadPlanAsync(CP6.Core.EFDbContext.CP6Context context,
            OperationsAccessV1 reader, ReturnStockPlanRefV1 intent, CancellationToken ct) =>
            source.ReadPlanAsync(context, reader, intent, ct);

        public Task<StockPostingAuthorityV1?> HoldCurrentAsync(CP6.Core.EFDbContext.CP6Context context,
            OperationsAccessV1 current, ReturnStockPlanRefV1 intent, CancellationToken ct) =>
            Task.FromResult(intent == held.Intent ? held : null);

        public Task<StockSourceClosureV1?> HoldClosureAsync(CP6.Core.EFDbContext.CP6Context context, OperationsAccessV1 current,
            ReturnStockPlanRefV1 intent, FulfilmentRefV1 decision, CancellationToken ct) =>
            Task.FromResult(intent == held.Intent && closure?.Decision == decision ? closure : null);

        public Task<StockSourceRejectionV1?> HoldFinalRejectionAsync(CP6.Core.EFDbContext.CP6Context context, OperationsAccessV1 current,
            StockPostingAuthorityV1 plan, CancellationToken ct) => source.HoldFinalRejectionAsync(context, current, plan, ct);

        public Task RequireFinalAsync(CP6.Core.EFDbContext.CP6Context context, OperationsAccessV1 current,
            StockPostingAuthorityV1 admitted, ReturnStockResponseV1 result, CancellationToken ct) =>
            source.RequireFinalAsync(context, current, admitted, result, ct);

        public Task<bool> CanReadOriginalAsync(CP6.Core.EFDbContext.CP6Context context, OperationsAccessV1 reader,
            StockPostingOriginalV1 original, CancellationToken ct) => source.CanReadOriginalAsync(context, reader, original, ct);
    }

    private async Task<string> WriteReceipt(InboundRequestRowV1 row, InboundFrozenPlanV1 plan, OperationsAccessV1 access,
        ReturnStockResponseV1 response, CancellationToken ct)
    {
        var result = response.Result ?? throw Error("IN_STOCK_RESULT_UNPROVEN", 503);
        var lines = plan.Manifest.Parts.ToDictionary(p => p.ClientLineKey, StringComparer.Ordinal);
        if (result.SemanticDigest != plan.StockEffectDigest || result.Roots.Length != lines.Count ||
            result.RelatedMovementIds.Length != lines.Count || result.Roots.Select(r => r.RootId).Distinct().Count() != lines.Count ||
            !lines.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(result.Roots.Select(r => r.LineKey)))
            throw Error("IN_STOCK_RESULT_UNPROVEN", 503);
        var stockLines = plan.StockRequest.Data.GetProperty("lines").EnumerateArray()
            .Select(x => x.Deserialize<ReturnStockReceiptLineV1>(WireOptions)!).ToDictionary(x => x.ClientLineKey, StringComparer.Ordinal);
        var receiptNo = await sequence.NextAsync("RC");
        var places = new List<(string Warehouse, string Location)>();
        foreach (var root in result.Roots)
            places.Add(await RequirePlace(access, stockLines[root.LineKey].Destination, ct));
        if (places.Select(p => p.Warehouse).Distinct(StringComparer.Ordinal).Count() != 1)
            throw Error("IN_STOCK_RESULT_UNPROVEN", 503);
        db.InboundReceipts.Add(new InboundReceipt
        {
            Id = Guid.NewGuid(), ReceiptNo = receiptNo, SourceType = row.SourceKind,
            WarehouseCd = places[0].Warehouse, ReceiveDateTime = plan.Manifest.OccurredAt.UtcDateTime,
            Status = InboundReceiptStatus.Confirmed, Creator = access.Actor, OperatorCd = access.Actor,
            WorkOrderNo = plan.WorkOrderNo
        });
        for (var i = 0; i < result.Roots.Length; i++)
        {
            var root = result.Roots[i];
            var part = lines[root.LineKey];
            var movementId = result.RelatedMovementIds[i];
            var movement = await db.StockTransactions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == movementId, ct);
            if (movement == null || root.RootId == Guid.Empty ||
                Quantity(root.Quantity) != Quantity(part.BaseQuantity) || movement.Qty != Quantity(root.Quantity) ||
                movement.WarehouseCd != places[i].Warehouse || movement.LocationCd != places[i].Location)
                throw Error("IN_STOCK_RESULT_UNPROVEN", 503);
            db.InboundReceiptDetails.Add(new InboundReceiptDetail
            {
                Id = Guid.NewGuid(), ReceiptNo = receiptNo, LineNo = i + 1, ProductCd = movement.ProductCd,
                LocationCd = places[i].Location, LotNo = movement.LotNo, UnitCd = part.BaseUomRef.Id,
                ReceivedQty = movement.Qty, StockTxnNo = movement.TxnNo, Creator = access.Actor
            });
        }
        await db.SaveChangesAsync(ct);
        access.AtCommit(t => access.RequireReceipt(receiptNo, t));
        return receiptNo;
    }
}
