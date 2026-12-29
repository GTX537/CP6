using System.Globalization;
using System.Numerics;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.GoodsReceiptStoreV1;
using static CP6.Core.Services.Pur.GoodsReceiptWireV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptProviderV1 : IInboundReceiptSourceV1
{
    private sealed record StoredConversion(FulfilmentRefV1 Ref, ReturnStockCodeV1 From, ReturnStockCodeV1 To,
        string Numerator, string Denominator);
    private sealed record StoredGrant(Guid Permit, FulfilmentRefV1 Reference, Guid PoRelease, FulfilmentRefV1 ProfessionalEvidence,
        string Quality, ReturnStockPlanRefV1 StockPlan, ReturnStockManifestV1 Manifest, ReturnStockPlanRequestV1 Posting,
        StockPostingLineAuthorityV1[] StockLines, StoredConversion[] Conversions, InboundSourceRangeV1[] Ranges);

    string IStockQuantitySourceV1.Producer => Producer;
    string IInboundReceiptSourceV1.SourceKind => "PURCHASE";

    public Task<GoodsReceiptCommandV1> IssueGrantAsync(Guid key, Guid receiptId, GoodsReceiptGrantInputV1 input, CancellationToken ct)
    {
        if (receiptId == Guid.Empty || !Reference(input.StockAndQualityEvidence)) throw Error("GR_REQUEST_INVALID", 400);
        return CommandAsync(key, "GRANT", new { receiptId, stockAndQualityEvidence = CanonicalReference(input.StockAndQualityEvidence) }, async (actor, token) =>
        {
            var receipt = await ReceiptForRead(receiptId, actor, await store.Capture(token), token);
            await HoldRoots(receipt, token);
            var cut = await store.Capture(token);
            var facts = await store.Facts(receiptId, cut, token);
            await DiscloseFacts(facts, actor, token);
            var prior = facts.SingleOrDefault(f => f.Kind == "GRANT");
            if (prior != null)
            {
                var committed = Read<StoredGrant>(prior.Body);
                if (!SameReference(committed.ProfessionalEvidence, input.StockAndQualityEvidence))
                    throw Error("GR_GRANT_CONFLICT", 409);
                return Result(key, "GRANT", receiptId, View(receipt, [prior]));
            }
            var budget = await CurrentBudget(receipt, actor, cut, token);
            var reader = new OperationsAccessV1(db, authority, await authority.AuthorityAsync(OperationsOwnerV1.Receipt, "query", token));
            var grant = await BuildGrant(receipt, budget, reader, input.StockAndQualityEvidence, cut, token)
                ?? throw Error("GR_STOCK_OR_QUALITY_UNPROVEN", 422);
            if (Envelope(receipt, grant).Length > MaxPurchaseBytes) throw Error("GR_IN_ENVELOPE_TOO_LARGE", 413);
            await authority.ValidateFinalAuthorityAsync(reader, actor, token);
            await store.AddFact(receiptId, "GRANT", 1, grant, token);
            return Result(key, "GRANT", receiptId, View(receipt, [new("GRANT", 1, Serialize(grant))]));
        }, ct);
    }

    private async Task<StoredGrant?> BuildGrant(GoodsReceiptFrozenV1 receipt, PurchaseReceiptBudgetV1 budget,
        OperationsAccessV1 access, FulfilmentRefV1 evidence, string cut, CancellationToken ct)
    {
        var proof = professional == null ? null : await professional.HoldStockAsync(db, access, receipt, evidence, ct);
        if (proof == null) return null;
        await RequireScope(proof.Tenant, proof.Environment, proof.Mode, proof.Transaction, ct);
        if (!SameReference(proof.Evidence, evidence) || proof.Use.Action != "RECEIVE" ||
            proof.PurchasingSite != receipt.Site || proof.PhysicalSite == Guid.Empty || !Reference(proof.Scope.DefinitionRef) ||
            proof.Lines.Length != receipt.Parts.Length || proof.Lines.Select(l => l.Part).Distinct().Count() != proof.Lines.Length)
            return null;
        var arrival = await ArrivalForRead(receipt.ArrivalId, access.ActorId, cut, ct);
        var ceilings = arrival.Lines.ToDictionary(l => l.Id, l => l.Quantity, StringComparer.Ordinal);
        var arrivalRef = Original(arrival.Id, "1", arrival);
        var proofParts = proof.Lines.ToDictionary(p => p.Part);
        var permit = StableId(new { receipt.Id, receipt.IntentHash, proof.Evidence, budget.Release });
        var grantRef = Original(permit, "1", new { receipt.Id, receipt.IntentHash, proof.Evidence, budget.Release });
        var manifestParts = new List<ReturnStockPartV1>();
        var stockLines = new List<StockPostingLineAuthorityV1>();
        var originals = new List<ReturnStockReceiptLineV1>();
        var ranges = new List<InboundSourceRangeV1>();
        var conversions = new Dictionary<FulfilmentRefV1, StoredConversion>();
        var pendingInspection = false;
        foreach (var part in receipt.Parts)
        {
            if (!proofParts.TryGetValue(part.Id, out var supplied)) return null;
            var suppliedLine = supplied.Line;
            var facts = supplied.Authority;
            var quality = suppliedLine.QualityBasis;
            if (quality == null || !Reference(quality.PolicyRef) || quality.PolicyRef != facts.QualityDecision ||
                quality.Kind is not ("EXPLICIT_SKIP" or "REQUIRES_INSPECTION") ||
                (quality.Kind == "REQUIRES_INSPECTION" ? facts.QualityState != "PENDING" : facts.QualityState != "RELEASED") ||
                facts.ProductCode != part.Item || facts.Dimensions != suppliedLine.Dimensions || facts.Use != proof.Use ||
                facts.Dimensions.SiteId != proof.PhysicalSite ||
                suppliedLine.SourceUse.InputUomRef != part.Unit || Quantity(suppliedLine.InputQuantity) != Quantity(part.Quantity))
                return null;
            pendingInspection |= quality.Kind == "REQUIRES_INSPECTION";
            var conversionRef = suppliedLine.SourceUse.ConversionRef;
            if (conversionRef != null)
            {
                if (!Reference(conversionRef) || supplied.Conversion is not { } conversion) return null;
                var stored = new StoredConversion(conversionRef, conversion.From, conversion.To,
                    conversion.Numerator.ToString(CultureInfo.InvariantCulture), conversion.Denominator.ToString(CultureInfo.InvariantCulture));
                if (conversions.TryGetValue(conversionRef, out var previous) && previous != stored) return null;
                conversions[conversionRef] = stored;
            }
            else if (supplied.Conversion != null) return null;

            var lineKey = part.Id.ToString("D");
            var baseQuantity = Fixed(Quantity(supplied.BaseQuantity));
            var allowance = Original(part.Id, "1", new { grantRef, part.Domain, baseQuantity, facts.Unit });
            var line = suppliedLine with { ClientLineKey = lineKey, InputQuantity = part.Quantity,
                SourceUse = new(part.Source, allowance, part.Unit, conversionRef) };
            var manifestPart = new ReturnStockPartV1(lineKey, part.Source, part.Occurrence, part.Quantity, part.Unit,
                baseQuantity, facts.Unit, allowance, StockPostingBusinessV1.Line(line));
            originals.Add(line);
            manifestParts.Add(manifestPart);
            stockLines.Add(facts with { LineKey = lineKey, Allowance = allowance, Ceiling = baseQuantity });
            ranges.Add(new(lineKey, arrivalRef, part.ArrivalLine, part.ArrivalRange, ceilings[part.ArrivalLine], grantRef, part.Occurrence));
        }
        var parent = Source(receipt.Id, null);
        var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", parent, "RECEIPT", "RECEIVE",
            receipt.OccurredAt, [.. manifestParts], grantRef, proof.Scope);
        var manifestRef = new FulfilmentRefV1(Producer, receipt.Id.ToString("D"), "1", RmaFormalStoreV1.Digest(manifest));
        var posting = new ReturnStockPlanRequestV1(parent, manifestRef, receipt.OccurredAt, proof.Use, proof.Pools,
            JsonSerializer.SerializeToElement(new { kind = "RECEIPT", lines = originals.ToArray() }, WireOptions), "采用采购原收货授权");
        var stockPlan = new ReturnStockPlanRefV1(receipt.Id, "1", RmaFormalStoreV1.Digest(posting));
        var grant = new StoredGrant(permit, grantRef, budget.Release, proof.Evidence,
            pendingInspection ? "PENDING" : "EXPLICIT_SKIP", stockPlan, manifest, posting, [.. stockLines],
            conversions.Values.OrderBy(c => c.Ref.Owner, StringComparer.Ordinal).ThenBy(c => c.Ref.Id, StringComparer.Ordinal).ToArray(), [.. ranges]);
        _ = StockPostingProviderV1.Validate(db, access, this, stockPlan, StockAuthority(receipt, grant, access));
        return grant;
    }

    private async Task<PurchaseReceiptBudgetV1> CurrentBudget(GoodsReceiptFrozenV1 receipt, Guid actor, string cut, CancellationToken ct)
    {
        var budget = await po.ReceiptBudget(receipt.PoId, actor, receipt.PoRevisionId, cut, ct);
        if (budget.Stopped?.Contains(receipt.Id)==true) throw Error("GR_PO_RECEIPT_STOPPED",409);
        CheckBudgets(receipt.Parts, await store.OccupiedRanges(receipt.PoId, receipt.ArrivalId, cut, ct), budget, receipt.ArrivalId, receipt.Id);
        return budget;
    }

    private StockPostingAuthorityV1 StockAuthority(GoodsReceiptFrozenV1 receipt, StoredGrant saved, OperationsAccessV1 access) =>
        new(new(db.CurrentTenantId, access.ActorId, receipt.Environment, "REAL", db.Database.CurrentTransaction!),
            saved.StockPlan, new(Producer, saved.Manifest.Parent.ExecutionKey), saved.Manifest, saved.Posting, saved.Reference,
            saved.StockLines, saved.Conversions.ToDictionary(c => c.Ref, c =>
                new StockPostingConversionV1(c.From, c.To, BigInteger.Parse(c.Numerator, CultureInfo.InvariantCulture),
                    BigInteger.Parse(c.Denominator, CultureInfo.InvariantCulture))));

    internal async Task<FulfilmentRefV1> RegisterInboundWithinOwnerAsync(OperationsAccessV1 caller,
        InboundReceiptProtocolV1 inlet, Guid receiptId, CancellationToken ct)
    {
        var entry = await ReadGrant(db, caller, receiptId, ct) ?? throw Hidden();
        var (receipt, grant) = entry;
        if (await new InboundReceiptStoreV1(db).ByPurchase(receiptId,ct)==null)
        {
            await HoldRoots(receipt,ct);
            await CurrentBudget(receipt,caller.ActorId,await store.Capture(ct),ct);
        }
        var envelope = Envelope(receipt, grant);
        return await inlet.RegisterPurchaseWithinOwnerAsync(caller, receiptId, grant.Permit, envelope, this, ct);
    }

    internal async Task<FulfilmentRefV1> RegisterAuthorizedInboundWithinOwnerAsync(OperationsAccessV1 caller,
        InboundReceiptProtocolV1 inlet, Guid receiptId, Guid originalPermit, string? ifMatch, CancellationToken ct)
    {
        var (receipt, grant) = await RequirePurchasePreparation(caller, receiptId, originalPermit, ifMatch, ct);
        return await inlet.RegisterPurchaseWithinOwnerAsync(caller, receiptId, grant.Permit, Envelope(receipt, grant), this, ct);
    }

    internal async Task RequirePurchasePreparationAsync(OperationsAccessV1 caller, Guid receiptId, Guid originalPermit,
        string? ifMatch, CancellationToken ct) =>
        _ = await RequirePurchasePreparation(caller, receiptId, originalPermit, ifMatch, ct);

    private async Task<(GoodsReceiptFrozenV1 Receipt, StoredGrant Grant)> RequirePurchasePreparation(OperationsAccessV1 caller,
        Guid receiptId, Guid originalPermit, string? ifMatch, CancellationToken ct)
    {
        var (receipt, grant) = await ReadGrant(db, caller, receiptId, ct) ?? throw Hidden();
        if (grant.Permit != originalPermit) throw Hidden();
        var facts = await store.Facts(receiptId, (await StockCommittedCutV1.Capture(db, ct)).For(db), ct);
        if (View(receipt, facts).ScopeTag != ifMatch) throw Error("GR_SCOPE_STALE", 412);
        if (facts.Any(fact => fact.Kind is "VOID" or "RECEIVED")) throw Error("IN_SOURCE_NOT_CURRENT", 409);
        await HoldRoots(receipt,ct);
        await CurrentBudget(receipt,caller.ActorId,await store.Capture(ct),ct);
        await RequireAction(caller.ActorId, "add", ct);
        caller.AtCommit(token => RequireAction(caller.ActorId, "add", token));
        return (receipt, grant);
    }

    private static byte[] Envelope(GoodsReceiptFrozenV1 receipt, StoredGrant grant) => Serialize(new
    {
        mode = "REAL",
        intent = new { operationId = receipt.Id, intentHash = receipt.IntentHash, poId = receipt.PoId,
            poRevisionId = receipt.PoRevisionId, permitId = grant.Permit, source = grant.Manifest.Parent,
            manifest = grant.Manifest, posting = grant.Posting, manifestRef = grant.Posting.ExecutionManifestRef }
    });

    private async Task<(GoodsReceiptFrozenV1 Receipt, StoredGrant Grant)?> ReadGrant(CP6Context context,
        OperationsAccessV1 access, Guid receiptId, CancellationToken ct, bool current = false)
    {
        if (!ReferenceEquals(context, db) || !access.OwnsContext(db)) return null;
        try
        {
            await RequireAction(access.ActorId, "query", ct);
            var cut = (await StockCommittedCutV1.Capture(db, ct)).For(db);
            var receipt = await ReceiptForRead(receiptId, access.ActorId, cut, ct);
            if (current)
            {
                await RequireAction(access.ActorId, "add", ct);
                await HoldRoots(receipt, ct);
                cut = (await StockCommittedCutV1.Capture(db, ct)).For(db);
            }
            var facts = await store.Facts(receiptId, cut, ct);
            await DiscloseFacts(facts, access.ActorId, ct);
            var fact = facts.SingleOrDefault(f => f.Kind == "GRANT");
            if (fact == null || current && facts.Any(f => f.Kind is "VOID" or "RECEIVED")) return null;
            var grant = Read<StoredGrant>(fact.Body);
            if (current)
            {
                var budget = await CurrentBudget(receipt, access.ActorId, cut, ct);
                var recomputed = await BuildGrant(receipt, budget, access, grant.ProfessionalEvidence, cut, ct);
                if (recomputed == null || Hash(grant) != Hash(recomputed)) return null;
            }
            return (receipt, grant);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { return null; }
    }

    async Task<bool> IInboundReceiptSourceV1.CanReadRequestAsync(CP6Context context, OperationsAccessV1 access,
        InboundRequestRowV1 request, CancellationToken ct) =>
        request.GrOperationId is { } id && await ReadGrant(context, access, id, ct) is { } entry &&
        request.EnvironmentId == entry.Receipt.Environment && request.Input.AsSpan().SequenceEqual(Envelope(entry.Receipt, entry.Grant));

    async Task<InboundGrantV1?> IInboundReceiptSourceV1.ReadCommittedGrantAsync(CP6Context context, OperationsAccessV1 access,
        InboundRequestRowV1 request, CancellationToken ct)
    {
        if (request.GrOperationId is not { } id || await ReadGrant(context, access, id, ct) is not { } entry ||
            request.EnvironmentId != entry.Receipt.Environment || !request.Input.AsSpan().SequenceEqual(Envelope(entry.Receipt, entry.Grant)))
            return null;
        return new(RequestRef(request), entry.Grant.Reference, entry.Receipt.IntentHash, entry.Grant.Ranges,
            StockAuthority(entry.Receipt, entry.Grant, access));
    }

    Task<FulfilmentRefV1?> IInboundReceiptSourceV1.HoldBeforeGrantClosureAsync(CP6Context context, OperationsAccessV1 access,
        InboundRequestRowV1 request, Guid closeKey, CancellationToken ct) => BeforeGrantClosure(context, access, request, closeKey, ct);

    async Task<StockPostingAuthorityV1?> IStockQuantitySourceV1.ReadPlanAsync(CP6Context context, OperationsAccessV1 access,
        ReturnStockPlanRefV1 intent, CancellationToken ct) =>
        await ReadGrant(context, access, intent.Id, ct) is { } entry && entry.Grant.StockPlan == intent
            ? StockAuthority(entry.Receipt, entry.Grant, access) : null;

    async Task<StockPostingAuthorityV1?> IStockQuantitySourceV1.HoldCurrentAsync(CP6Context context, OperationsAccessV1 access,
        ReturnStockPlanRefV1 intent, CancellationToken ct) =>
        await ReadGrant(context, access, intent.Id, ct, current: true) is { } entry && entry.Grant.StockPlan == intent
            ? StockAuthority(entry.Receipt, entry.Grant, access) : null;

    async Task IStockQuantitySourceV1.RequireFinalAsync(CP6Context context, OperationsAccessV1 access,
        StockPostingAuthorityV1 admitted, ReturnStockResponseV1 result, CancellationToken ct)
    {
        if (result.Status == "SEALED_NO_EFFECT")
        {
            await RequirePurchaseSeal(context,access,admitted,result,ct);
            return;
        }
        var entry = await ReadGrant(context, access, admitted.Intent.Id, ct, current: true) ?? throw Hidden();
        if (entry.Grant.StockPlan != admitted.Intent || entry.Grant.Reference != admitted.Authority)
            throw Error("GR_GRANT_CONFLICT", 409);
        if (result.Status != "SUCCEEDED") return;
        var roots = result.Result?.Roots ?? throw Error("GR_STOCK_RESULT_UNPROVEN", 409);
        if (roots.Length != entry.Grant.Manifest.Parts.Length ||
            !roots.Select(r => r.LineKey).ToHashSet(StringComparer.Ordinal).SetEquals(entry.Grant.Manifest.Parts.Select(p => p.ClientLineKey)) ||
            roots.Any(r => r.RootId == Guid.Empty || Quantity(r.Quantity) != Quantity(entry.Grant.Manifest.Parts.Single(p => p.ClientLineKey == r.LineKey).BaseQuantity)))
            throw Error("GR_STOCK_RESULT_UNPROVEN", 409);
        await store.AddFact(entry.Receipt.Id, "RECEIVED", 1, result, ct);
    }

    async Task<bool> IStockQuantitySourceV1.CanReadOriginalAsync(CP6Context context, OperationsAccessV1 access,
        StockPostingOriginalV1 original, CancellationToken ct)
    {
        if (!ReferenceEquals(context, db) || !access.OwnsContext(db)) return false;
        var cut = await store.Capture(ct);
        var receipt = await db.Database.SqlQuery<Guid>($"""
            SELECT root_id AS "Value" FROM cp6_pur_gr_v1.facts
            WHERE tenant_id={db.CurrentTenantId} AND kind='RECEIVED'
              AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
              AND pg_catalog.pg_visible_in_snapshot(writer_xid,cast({cut} AS pg_snapshot))
              AND (convert_from(original,'UTF8')::jsonb->>'operationId')::uuid={original.Id}
            """).SingleOrDefaultAsync(ct);
        if (receipt == Guid.Empty && original.Owner == "WMS-STOCK-01")
        {
            // 真实封闭没有 RECEIVED，沿库存原意图回到同一 GR，再核许可及当前披露。
            receipt = await db.Database.SqlQuery<Guid>($"""
                SELECT r.intent_id AS "Value" FROM cp6_stock_posting_v1.results r
                JOIN cp6_stock_posting_v1.executions e ON e.tenant_id=r.tenant_id AND e.terminal_owner=r.owner AND e.terminal_id=r.terminal_id
                WHERE r.tenant_id={db.CurrentTenantId} AND r.owner={original.Owner} AND r.terminal_id={original.Id}
                  AND e.result_digest={original.Digest} AND e.producer={Producer}
                  AND e.execution_key='GR/'||r.intent_id::text||'/RECEIVE'
                  AND convert_from(r.body,'UTF8')::jsonb->>'status'='SEALED_NO_EFFECT'
                  AND cp6_pur_gr_v1.committed_tuple(r.xmin) AND cp6_pur_gr_v1.committed_tuple(e.xmin)
                """).SingleOrDefaultAsync(ct);
        }
        return receipt != Guid.Empty && await ReadGrant(context, access, receipt, ct) != null;
    }

    private sealed record PostedGrant(GoodsReceiptFrozenV1 Receipt, StoredGrant Grant, ReturnStockResponseV1 Stock);

    // 只提供现有 Stock 门所需的原计划地址。调用方持 Stock／IN 后用 ReadSourceForAdmission 完成披露与实收核对。
    internal async Task<StockPostingSourceCutV1?> LocateStockForAdmissionAsync(ReceiptAdmission held, OperationsAccessV1 reader,
        ReturnStockPlanRefV1 intent, CancellationToken ct)
    {
        if (!reader.OwnsContext(db) || intent.Id != held.Receipt) return null;
        try
        {
            await RequireReceiptAdmission(held, reader.ActorId, ct);
            await RequireAction(reader.ActorId, "query", ct);
            var cut = await store.Capture(ct);
            var row = await store.Receipt(held.Receipt, cut, ct) ?? throw Hidden();
            var receipt = Read<GoodsReceiptFrozenV1>(row.Body);
            var original = (await store.Facts(receipt.Id, cut, ct)).SingleOrDefault(f => f.Kind == "GRANT") ?? throw Hidden();
            var grant = Read<StoredGrant>(original.Body);
            if (grant.StockPlan != intent) return null;
            return StockPostingProviderV1.Validate(db, reader, this, intent, StockAuthority(receipt, grant, reader));
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { return null; }
    }

    private async Task<PostedGrant> ReadPostedGrantForAdmission(ReceiptAdmission held, Guid actor,
        Action<Func<CancellationToken, Task>> atCommit, CancellationToken ct)
    {
        var (receipt, grant, facts) = await DisclosePostedFacts(held, actor, atCommit, ct);
        if (held is StockLeafAdmission stock)
        {
            var posted = ValidatePostedGrant(receipt, grant, facts.Where(f => f.Kind != "VOID").ToArray());
            if ((await TraceAdmissionScope(posted, facts, stock.Part, actor, ct)).Last != null) throw Hidden();
            return posted;
        }
        return ValidatePostedGrant(receipt, grant, facts);
    }

    private async Task<(GoodsReceiptFrozenV1 Receipt, StoredGrant Grant, Fact[] Facts)> DisclosePostedFacts(
        ReceiptAdmission held, Guid actor, Action<Func<CancellationToken, Task>> atCommit, CancellationToken ct,
        string? disclosedBatchCut = null)
    {
        await RequireReceiptAdmission(held, actor, ct);
        await RequireAction(actor, "query", ct);
        var cut = disclosedBatchCut ?? await store.Capture(ct);
        var row = await store.Receipt(held.Receipt, cut, ct) ?? throw Hidden();
        var receipt = Read<GoodsReceiptFrozenV1>(row.Body);
        var arrivalRow = await store.Arrival(held.Arrival, cut, ct) ?? throw Hidden();
        var arrival = Read<GoodsReceiptArrivalV1>(arrivalRow.Body);
        if (receipt.Id != held.Receipt || receipt.IntentHash != row.Digest || receipt.ArrivalId != arrival.Id ||
            receipt.PoId != held.Order.Order || arrival.PoId != receipt.PoId || arrivalRow.Digest != Hash(arrival) ||
            receipt.Environment != held.Lease.Snapshot.EnvironmentId || receipt.Environment != await store.Environment(ct)) throw Hidden();
        if (disclosedBatchCut == null)
            await po.RequireReceiptDisclosureForAdmissionAsync(held.Order, actor, atCommit, ct);
        var evidence = professional as IGoodsReceiptAdmissionProfessionalSourceV1 ?? throw Hidden();
        if (!await evidence.CanReadArrivalForAdmissionAsync(db, actor, arrival.Evidence, ct)) throw Hidden();

        var facts = await store.Facts(receipt.Id, cut, ct);
        var original = facts.SingleOrDefault(f => f.Kind == "GRANT") ?? throw Hidden();
        var grant = Read<StoredGrant>(original.Body);
        if (!await evidence.CanReadReceiptEvidenceForAdmissionAsync(db, actor, grant.ProfessionalEvidence, ct)) throw Hidden();
        return (receipt, grant, facts);
    }

    private static PostedGrant ValidatePostedGrant(GoodsReceiptFrozenV1 receipt, StoredGrant grant, Fact[] facts)
    {
        var received = facts.SingleOrDefault(f => f.Kind == "RECEIVED") ?? throw Hidden();
        if (facts.Any(f => f.Kind == "VOID")) throw Hidden();
        var stock = Read<ReturnStockResponseV1>(received.Body);
        if (stock is not { Status: "SUCCEEDED", CommitKnowledge: "COMMITTED", Simulation: false, Result.Roots: { } roots } ||
            stock.OperationId == Guid.Empty || stock.Locator.Producer != Producer ||
            stock.Locator.ExecutionKey != grant.Manifest.Parent.ExecutionKey ||
            grant.StockPlan.Id != receipt.Id || grant.StockPlan.Digest != RmaFormalStoreV1.Digest(grant.Posting) ||
            grant.Reference != Original(grant.Permit, "1", new { receipt.Id, receipt.IntentHash, Evidence = grant.ProfessionalEvidence, Release = grant.PoRelease }) ||
            roots.Length != receipt.Parts.Length || grant.Manifest.Parts.Length != roots.Length ||
            !receipt.Parts.Select(p => p.Id).ToHashSet().SetEquals(roots.Select(r => Guid.TryParse(r.LineKey, out var id) ? id : Guid.Empty)) ||
            roots.Any(r => r.RootId == Guid.Empty || !Guid.TryParse(r.LineKey, out var part) ||
                !grant.Manifest.Parts.Any(p => Guid.TryParse(p.ClientLineKey, out var originalPart) && originalPart == part &&
                    Quantity(p.BaseQuantity) == Quantity(r.Quantity))))
            throw Hidden();
        return new(receipt, grant, stock);
    }

    private async Task<PostedGrant?> ReadPostedGrantForAdmission(ReceiptAdmission held, OperationsAccessV1 reader, CancellationToken ct,
        Func<PostedGrant, bool> matches)
    {
        if (!reader.OwnsContext(db)) return null;
        try
        {
            if (held is MoveReceipt move)
            {
                await RequireReceiptAdmission(held, reader.ActorId, ct);
                return move.Posted is { } posted && matches(posted) ? posted : null;
            }
            var checks = new List<Func<CancellationToken, Task>>();
            var entry = await ReadPostedGrantForAdmission(held, reader.ActorId, checks.Add, ct);
            if (!matches(entry)) return null;
            // IN 和 Stock 的提交回调会再次调用采购来源。一次登记到原调用者，复查时不得修改其回调集合。
            if (held.FinalRegistered) return entry;
            held.Reader.AtCommit(async token =>
            {
                await held.Fence.ValidateAsync(held.Lease, token);
                var final = await ReadPostedGrantForAdmission(held, held.Actor, _ => { }, token);
                if (Hash(final) != Hash(entry)) throw Hidden();
                foreach (var check in checks) await check(token);
            });
            held.FinalRegistered = true;
            return entry;
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { return null; }
    }

    // 只供已安排锁序的原结果读取；正常准备和过账依旧采用已注册的采购写参加者。
    internal IInboundReceiptSourceV1 ReadSourceForAdmission(ReceiptAdmission held) => new ReceiptAdmissionSource(this, held);

    private sealed class ReceiptAdmissionSource(GoodsReceiptProviderV1 owner, ReceiptAdmission held,
        PostedGrant? reassessed = null) : IInboundReceiptSourceV1
    {
        public string Producer => GoodsReceiptWireV1.Producer;
        public string SourceKind => "PURCHASE";

        private async Task<PostedGrant?> Match(OperationsAccessV1 access, CancellationToken ct, Func<PostedGrant, bool> matches)
        {
            if (reassessed == null) return await owner.ReadPostedGrantForAdmission(held, access, ct, matches);
            if (!access.OwnsContext(owner.db)) return null;
            await owner.RequireReceiptAdmission(held, access.ActorId, ct);
            return matches(reassessed) ? reassessed : null;
        }

        public async Task<bool> CanReadRequestAsync(CP6Context context, OperationsAccessV1 access, InboundRequestRowV1 request,
            CancellationToken ct) => await ReadCommittedGrantAsync(context, access, request, ct) != null;

        public async Task<InboundGrantV1?> ReadCommittedGrantAsync(CP6Context context, OperationsAccessV1 access, InboundRequestRowV1 request,
            CancellationToken ct)
        {
            if (!ReferenceEquals(context, owner.db) || request.GrOperationId != held.Receipt ||
                await Match(access, ct, MatchesRequest) is not { } entry)
                return null;
            return new(RequestRef(request), entry.Grant.Reference, entry.Receipt.IntentHash, entry.Grant.Ranges,
                owner.StockAuthority(entry.Receipt, entry.Grant, access));

            bool MatchesRequest(PostedGrant candidate) => request.RequestKey == candidate.Grant.Permit &&
                request.EnvironmentId == candidate.Receipt.Environment && request.SourceKind == SourceKind &&
                request.Input.AsSpan().SequenceEqual(Envelope(candidate.Receipt, candidate.Grant));
        }

        public async Task<StockPostingAuthorityV1?> ReadPlanAsync(CP6Context context, OperationsAccessV1 access, ReturnStockPlanRefV1 intent,
            CancellationToken ct) => ReferenceEquals(context, owner.db) && intent.Id == held.Receipt &&
                await Match(access, ct, candidate => candidate.Grant.StockPlan == intent) is { } entry
                ? owner.StockAuthority(entry.Receipt, entry.Grant, access) : null;

        public async Task<bool> CanReadOriginalAsync(CP6Context context, OperationsAccessV1 access, StockPostingOriginalV1 original,
            CancellationToken ct) => ReferenceEquals(context, owner.db) && original.Owner == StockPlanContractV1.Owner &&
                await Match(access, ct, candidate => original.Id == candidate.Stock.OperationId &&
                    original.Digest == RmaFormalStoreV1.Digest(candidate.Stock)) != null;

        public Task<StockPostingAuthorityV1?> HoldCurrentAsync(CP6Context context, OperationsAccessV1 access, ReturnStockPlanRefV1 intent,
            CancellationToken ct) => throw BpUseScopeGate.Unproven();

        public Task<FulfilmentRefV1?> HoldBeforeGrantClosureAsync(CP6Context context, OperationsAccessV1 access, InboundRequestRowV1 request,
            Guid closeKey, CancellationToken ct) => throw BpUseScopeGate.Unproven();

        public Task RequireFinalAsync(CP6Context context, OperationsAccessV1 access, StockPostingAuthorityV1 admitted, ReturnStockResponseV1 result,
            CancellationToken ct) => throw BpUseScopeGate.Unproven();
    }
}
