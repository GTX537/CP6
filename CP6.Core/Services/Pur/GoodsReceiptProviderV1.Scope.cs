using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Pur.GoodsReceiptStoreV1;
using static CP6.Core.Services.Pur.GoodsReceiptWireV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptProviderV1
{
    internal static GoodsReceiptLeafV1[] MakeParts(Guid receipt, Guid environment, GoodsReceiptArrivalV1 arrival,
        PurchaseReceiptBudgetV1 budget, GoodsReceiptSliceInputV1[] inputs)
    {
        var arrivalLines = arrival.Lines.ToDictionary(l => l.Id, StringComparer.Ordinal);
        var schedules = budget.Schedules.ToDictionary(s => s.Id);
        var parts = new List<GoodsReceiptLeafV1>(inputs.Length);
        foreach (var input in inputs)
        {
            if (!arrivalLines.TryGetValue(input.ArrivalLine, out var line) ||
                !schedules.TryGetValue(input.ScheduleId, out var schedule) || schedule.Line != input.PoLineId ||
                line.Item != schedule.Item || line.Unit.Id != schedule.Uom ||
                !schedule.Portions.Any(p => p.EffectId == input.PortionId))
                throw Error("GR_PO_LEAF_UNPROVEN", 409);
            var from = Quantity(input.Range.From);
            var to = Quantity(input.Range.To);
            var amount = to - from;
            if (amount <= 0 || to > Quantity(line.Quantity) || decimal.Round(amount, 6) != amount)
                throw Error("GR_ARRIVAL_RANGE_INVALID", 422);
            var range = Range(from, to);
            var occurrence = StableId(new { environment, arrivalId = arrival.Id, arrivalLine = line.Id });
            var part = StableId(new { occurrence, range });
            var domain = Original(part, "1", new { reference = arrival.Evidence, line.Unit, range, part });
            parts.Add(new(part, input.ArrivalLine, range, input.PoLineId, schedule.Id, input.PortionId, line.Item,
                line.Unit, Fixed(amount), domain, Source(receipt, part), new(Producer, occurrence.ToString("D"), part.ToString("D"))));
        }
        foreach (var line in parts.GroupBy(p => p.ArrivalLine, StringComparer.Ordinal))
        {
            var end = 0m;
            foreach (var part in line.OrderBy(p => Quantity(p.ArrivalRange.From)))
            {
                if (Quantity(part.ArrivalRange.From) < end) throw Error("GR_ARRIVAL_RANGE_OCCUPIED", 409);
                end = Quantity(part.ArrivalRange.To);
            }
        }
        return parts.ToArray();
    }

    internal static void CheckBudgets(GoodsReceiptLeafV1[] parts, Occupied[] occupied, PurchaseReceiptBudgetV1 budget,
        Guid arrival, Guid? existingReceipt = null)
    {
        var relevant = occupied.Where(r => r.Receipt != existingReceipt).ToArray();
        var scheduleIds = parts.Select(p => p.ScheduleId).ToHashSet();
        var portionIds = parts.Select(p => p.PortionId).ToHashSet();
        // 暂存量保留互斥，但不得当成已完成收货或有效授权。
        if (relevant.Any(r => r.Staged && (scheduleIds.Contains(r.Schedule) || portionIds.Contains(r.Portion))))
            throw Error("GR_BUDGET_PENDING", 409);
        foreach (var part in parts)
            if (relevant.Any(r => r.Arrival == arrival && r.Line == part.ArrivalLine &&
                r.From < Quantity(part.ArrivalRange.To) && r.To > Quantity(part.ArrivalRange.From)))
                throw Error("GR_ARRIVAL_RANGE_OCCUPIED", 409);

        var schedules = budget.Schedules.ToDictionary(s => s.Id);
        foreach (var bySchedule in parts.GroupBy(p => p.ScheduleId))
        {
            if (!schedules.TryGetValue(bySchedule.Key, out var schedule))
                throw Error("GR_PO_BUDGET_UNPROVEN", 409);
            var committed = relevant.Where(r => !r.Staged && r.Schedule == schedule.Id &&
                budget.Stopped?.Contains(r.Receipt)!=true).ToArray();
            if (bySchedule.Sum(p => Quantity(p.Quantity)) + committed.Sum(r => r.PoQuantity) > schedule.Ceiling)
                throw Error("GR_PO_OVER_RECEIPT", 409);
            var portions = schedule.Portions.ToDictionary(p => p.EffectId);
            foreach (var byPortion in bySchedule.GroupBy(p => p.PortionId))
            {
                if (!portions.TryGetValue(byPortion.Key, out var current)) throw Error("GR_PO_BUDGET_UNPROVEN", 409);
                if (byPortion.Sum(p => Quantity(p.Quantity)) + committed.Where(r => r.Portion == current.EffectId).Sum(r => r.PoQuantity) >
                    current.Ceiling)
                    throw Error("GR_PO_OVER_RECEIPT", 409);
            }
        }
    }

    private static GoodsReceiptViewV1 View(GoodsReceiptFrozenV1 receipt, Fact[] facts)
    {
        var grant = facts.SingleOrDefault(f => f.Kind == "GRANT");
        var received = facts.SingleOrDefault(f => f.Kind == "RECEIVED");
        var correction = facts.LastOrDefault(f => f.Kind == "VOID");
        var originalGrant = grant == null ? null : Read<StoredGrant>(grant.Body);
        var stock = received == null ? null : Read<ReturnStockResponseV1>(received.Body);
        var stockPlan = originalGrant?.Manifest.Parts.ToDictionary(p => Guid.Parse(p.ClientLineKey));
        var reported = stock?.Result?.Roots.ToDictionary(r => Guid.Parse(r.LineKey));
        var ranges = correction == null ? receipt.Parts.Select(part => new GoodsReceiptLineScopeV1(part.Id,
            [Range(0, Quantity(stockPlan?.GetValueOrDefault(part.Id)?.BaseQuantity ?? part.Quantity))], [])).ToArray()
            : Read<StoredVoid>(correction.Body).Scope;
        var scopes = ranges.ToDictionary(r => r.PartId);
        var amounts = receipt.Parts.Select(part =>
        {
            var posting = stockPlan?.GetValueOrDefault(part.Id);
            var physical = reported?.GetValueOrDefault(part.Id);
            var stockMode = originalGrant?.StockLines.Single(l => Guid.Parse(l.LineKey) == part.Id).QualityState;
            var quality = correction != null ? "SCOPE_CONFLICT" : stockMode switch
            {
                "PENDING" => "PENDING",
                "RELEASED" => "EXPLICIT_SKIP",
                _ => "UNKNOWN"
            };
            var domain = posting == null ? part.Domain : Original(part.Id, physical == null ? "2" : "3", new { initial = part.Domain, posting.BaseUomRef,
                posting.BaseQuantity, RootId = physical?.RootId, OperationId = stock?.OperationId });
            return new GoodsReceiptLineAmountsV1(part.Id, domain, posting?.BaseUomRef ?? part.Unit,
                Fixed(scopes[part.Id].Effective.Sum(span => Quantity(span.To) - Quantity(span.From))),
                physical?.Quantity, physical?.RootId, quality);
        }).ToArray();
        return new(receipt.Id, receipt.ArrivalId, receipt.PoId, receipt.PoRevisionId, receipt.IntentHash,
            "1", (correction?.Revision ?? 1L).ToString(CultureInfo.InvariantCulture),
            correction == null ? grant == null ? "REGISTERED" : "AUTHORIZED" : "VOID_SUCCESSOR",
            received == null ? "NOT_RECEIVED" : "RECEIVED",
            correction != null ? "SCOPE_CONFLICT" : originalGrant?.Quality ?? "UNKNOWN",
            receipt.Parts, ranges, amounts, originalGrant?.Reference, stock?.OperationId);
    }

    private sealed record StoredVoid(FulfilmentRefV1 Correction, GoodsReceiptLineScopeV1[] Scope);

    internal GrResumeSignalsV1? ResumeSignals { get; set; }

    public async Task<GoodsReceiptCommandV1> ApplyVoidAsync(Guid key, Guid receiptId, string? ifMatch,
        GoodsReceiptVoidInputV1 input, CancellationToken ct)
    {
        if (receiptId == Guid.Empty || !Reference(input.Correction)) throw Error("GR_REQUEST_INVALID", 400);
        var result = await CommandAsync(key, "VOID", new { receiptId, ifMatch, correction = CanonicalReference(input.Correction) }, async (actor, token) =>
        {
            var receipt = await ReceiptForRead(receiptId, actor, await store.Capture(token), token);
            await RequireAction(actor, "scope.void", token);
            await HoldRoots(receipt, token);
            var cut = await store.Capture(token);
            var facts = await store.Facts(receiptId, cut, token);
            await DiscloseFacts(facts, actor, token);
            var view = View(receipt, facts);
            var oldVoid = facts.Where(f => f.Kind == "VOID").Select(f => (f.Revision, Original: Read<StoredVoid>(f.Body)))
                .SingleOrDefault(f => SameReference(f.Original.Correction, input.Correction));
            if (oldVoid.Original != null)
                return Result(key, "VOID", receiptId, View(receipt, facts.Where(f => f.Kind != "VOID" || f.Revision <= oldVoid.Revision).ToArray()));
            if (!string.Equals(ifMatch, Tag(view), StringComparison.Ordinal)) throw Error("GR_SCOPE_STALE", 412);
            var evidence = professional == null ? null : await professional.HoldVoidAsync(db, actor, input.Correction, token);
            if (evidence == null || view.StockOperation == null || !SameReference(evidence.Correction, input.Correction) ||
                evidence.Receipt != receiptId || evidence.StockOperation != view.StockOperation ||
                evidence.BaseScope.ToString(CultureInfo.InvariantCulture) != view.ScopeVersion)
                throw Error("GR_VOID_UNPROVEN", 422);
            await RequireScope(evidence.Tenant, evidence.Environment, evidence.Mode, evidence.Transaction, token);
            var grant = Read<StoredGrant>(facts.Single(f => f.Kind == "GRANT").Body);
            var domainMaxima = grant.Manifest.Parts.ToDictionary(p => Guid.Parse(p.ClientLineKey), p => Quantity(p.BaseQuantity));
            var successor = ValidateVoid(receipt, view.Scope, evidence.Scope, domainMaxima);
            var revision = evidence.BaseScope + 1;
            var saved = new StoredVoid(CanonicalReference(input.Correction), successor);
            await IqcSourceBarrierV1.ReopenAsync(db, actor, receipt, view.Scope, successor, saved.Correction, revision, token);
            await store.AddFact(receiptId, "VOID", revision, saved, token);
            await new GoodsReceiptAcceptanceStoreV1(db).Enqueue(receiptId,
                StableId(new { receiptId, revision }), "SCOPE_CHANGED", new { receiptId, revision, saved.Correction }, token);
            return Result(key, "VOID", receiptId, View(receipt, [.. facts, new("VOID", revision, Serialize(saved))]));
        }, ct);
        ResumeSignals?.Notify(db.CurrentTenantId, receiptId);
        return result;
    }

    public static string CurrentScopeTag(GoodsReceiptViewV1 receipt) => Tag(receipt);

    internal static GoodsReceiptLineScopeV1[] ValidateVoid(GoodsReceiptFrozenV1 receipt, GoodsReceiptLineScopeV1[] prior,
        GoodsReceiptLineScopeV1[] requested, IReadOnlyDictionary<Guid, decimal>? originalBaseQuantities = null)
    {
        if (requested.Length == 0 || requested.Select(l => l.PartId).Distinct().Count() != requested.Length)
            throw Error("GR_VOID_SCOPE_INVALID", 422);
        var incoming = requested.ToDictionary(l => l.PartId);
        if (incoming.Keys.Except(prior.Select(p => p.PartId)).Any()) throw Error("GR_VOID_SCOPE_INVALID", 422);
        var old = prior.ToDictionary(l => l.PartId);
        var successor = receipt.Parts.Select(part =>
        {
            var before = old[part.Id];
            if (!incoming.TryGetValue(part.Id, out var after)) return before;
            var active = CanonicalRanges(after.Effective);
            var excluded = CanonicalRanges(after.Excluded);
            var position = 0m;
            foreach (var span in active.Concat(excluded).OrderBy(s => Quantity(s.From)))
            {
                if (Quantity(span.From) != position || Quantity(span.To) <= position)
                    throw Error("GR_VOID_SCOPE_INVALID", 422);
                position = Quantity(span.To);
            }
            if (position != (originalBaseQuantities?.GetValueOrDefault(part.Id) ?? Quantity(part.Quantity)) || active.Any(s => !before.Effective.Any(p =>
                    Quantity(p.From) <= Quantity(s.From) && Quantity(s.To) <= Quantity(p.To))))
                throw Error("GR_VOID_SCOPE_INVALID", 422);
            return new GoodsReceiptLineScopeV1(part.Id, active, excluded);
        }).ToArray();
        if (Hash(prior) == Hash(successor)) throw Error("GR_VOID_SCOPE_INVALID", 422);
        return successor;

        static FulfilmentRangeV1[] CanonicalRanges(FulfilmentRangeV1[] ranges)
        {
            var result = new List<FulfilmentRangeV1>();
            foreach (var item in ranges.OrderBy(r => Quantity(r.From)))
            {
                var from = Quantity(item.From);
                var to = Quantity(item.To);
                if (to <= from || result.Count > 0 && from < Quantity(result[^1].To))
                    throw Error("GR_VOID_SCOPE_INVALID", 422);
                if (result.Count > 0 && from == Quantity(result[^1].To))
                    result[^1] = Range(Quantity(result[^1].From), to);
                else result.Add(Range(from, to));
            }
            return [.. result];
        }
    }

    private async Task HoldRoots(GoodsReceiptFrozenV1 receipt, CancellationToken ct)
    {
        await po.HoldReceiptOrder(receipt.PoId, store, ct);
        await store.HoldArrival(receipt.ArrivalId, ct);
        await store.HoldReceipt(receipt.Id, ct);
    }

    internal record ReceiptAdmission(GoodsReceiptProviderV1 Provider, ScopeAuthorizationFenceV1 Fence,
        ScopeAuthorizationLeaseV1 Lease, OperationsAccessV1 Reader, Guid Receipt, Guid Arrival, PurchaseReceiptOrderLocksV1 Order)
    {
        internal Guid Actor => Reader.ActorId;
        internal bool FinalRegistered { get; set; }
        internal bool ReassessmentOptionsOnly { get; init; }
    }

    // 调用方持有 Scope。采购先持前序根，调用方随后可以按全序持 Stock 和 IN，最后再做原件披露。
    internal Task<ReceiptAdmission> HoldReceiptForAdmissionAsync(OperationsAccessV1 reader, ScopeAuthorizationFenceV1 fence,
        ScopeAuthorizationLeaseV1 lease, Guid receiptId, CancellationToken ct) =>
        ReceiptForAdmission(reader, fence, lease, receiptId, false, ct);

    private async Task<ReceiptAdmission> ReceiptForAdmission(OperationsAccessV1 reader, ScopeAuthorizationFenceV1 fence,
        ScopeAuthorizationLeaseV1 lease, Guid receiptId, bool optionsOnly, CancellationToken ct)
    {
        if (!reader.OwnsContext(db) || !fence.Owns(db)) throw BpUseScopeGate.Unproven();
        await fence.ValidateAsync(lease, ct);
        try
        {
            var original = await LocateReceipt(lease, receiptId, await store.Capture(ct), ct);
            var order = await po.HoldReceiptOrderForAdmissionAsync(original.PoId, reader.ActorId, store, ct);
            // 选项只读已提交原件。ApplyVoidAsync 必先取得上面的同一订单锁，返回前再复核更正事实。
            if (!optionsOnly)
            {
                await store.HoldArrival(original.ArrivalId, ct);
                await store.HoldReceipt(original.Id, ct);
            }
            var held = new ReceiptAdmission(this, fence, lease, reader, original.Id, original.ArrivalId, order)
                { ReassessmentOptionsOnly = optionsOnly };
            await store.Hold(AdmissionAddress(held), () => Task.CompletedTask, ct);
            return held;
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw Hidden(); }
    }

    private static string AdmissionAddress(ReceiptAdmission held) => held.ReassessmentOptionsOnly
        ? $"receipt-options/{held.Receipt:D}/{held.Actor:D}" : $"receipt-admission/{held.Receipt:D}/{held.Actor:D}";

    private async Task<GoodsReceiptFrozenV1> LocateReceipt(ScopeAuthorizationLeaseV1 lease, Guid receiptId,
        string cut, CancellationToken ct)
    {
        var row = await store.Receipt(receiptId, cut, ct) ?? throw Hidden();
        var original = Read<GoodsReceiptFrozenV1>(row.Body);
        if (original.Environment != lease.Snapshot.EnvironmentId || original.Id != receiptId || original.IntentHash != row.Digest)
            throw Hidden();
        return original;
    }

    private async Task RequireReceiptAdmission(ReceiptAdmission held, Guid actor, CancellationToken ct)
    {
        held.Fence.RequireTransaction();
        if (!ReferenceEquals(held.Provider, this) || held.Lease.Transaction != db.Database.CurrentTransaction?.TransactionId ||
            held.Lease.Snapshot.TenantId != db.CurrentTenantId || actor != held.Actor) throw BpUseScopeGate.Unproven();
        // 锁登记随保存点回滚。读取阶段不得逆序补取任何已丢失的采购锁。
        await store.Hold(AdmissionAddress(held), () => throw BpUseScopeGate.LockUnproven(), ct);
    }
}
