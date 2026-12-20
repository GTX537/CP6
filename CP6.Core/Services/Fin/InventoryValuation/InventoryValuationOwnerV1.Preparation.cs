using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Wms;
using CP6.Entity.Contracts.Wire;
using CP6.Entity.Contracts.FinInventory;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

public sealed partial class InventoryValuationOwnerV1
{
    private sealed record Current(byte[] Envelope, byte[] Portion, string Core, long Revision,
        string Head, long Balance, Guid? Effect, Guid Uow, DateTimeOffset ObservedAt, string Status,
        byte[] Ownership, byte[]? Evidence);
    private sealed record Frame(Physical Physical, Cut Cut, Current? Current, Input? Input, InventoryEvidenceV1? Evidence,
        string Head, string Pool, long PoolVersion, JsonElement Source, JsonElement Portion, JsonElement Ownership,
        FulfilmentRefV1 SourceRef, FulfilmentRefV1 PortionRef, FulfilmentRefV1 OwnershipRef,
        InventoryPreparationV1 Preparation, string Core, string? Raw, string? Final, PoolState? HeldPool);

    private async Task<Frame> Resolve(Session session, ManufacturingFinanceScopeV1.LedgerRow book, Physical physical,
        Cut cut, Guid command, CancellationToken ct, bool preparing = false)
    {
        var target = physical.Target;
        var part = target.Part;
        var line = physical.Line;
        var leaf = line.Leaf;
        var scope = physical.Scope;
        var current = await db.Database.SqlQuery<Current>($"""
            SELECT s.envelope AS "Envelope",s.portion AS "Portion",s.core_digest AS "Core",h.revision AS "Revision",
              h.head_digest AS "Head",h.balance_version AS "Balance",e.effect_id AS "Effect",
              coalesce(e.uow_id,o.uow_id) AS "Uow",o.observed_at AS "ObservedAt",o.status AS "Status",
              o.ownership AS "Ownership",o.evidence AS "Evidence"
            FROM cp6_fin_inv_v1.sources s JOIN cp6_fin_inv_v1.current_heads h USING(tenant_id,ledger_id,part_id)
            JOIN cp6_fin_inv_v1.observations o USING(tenant_id,ledger_id,part_id,revision,head_digest)
            LEFT JOIN cp6_fin_inv_v1.effects e USING(tenant_id,ledger_id,part_id)
            WHERE s.tenant_id={Tenant} AND s.ledger_id={book.Id} AND s.part_id={part}
            """).SingleOrDefaultAsync(ct);
        var input = await Latest(target, cut, ct);
        if (input is { WithinCut: false }) throw Stale("INV_GATE_SOURCE_CAS_MISMATCH");
        InventoryEvidenceV1? proof;
        try { proof = input == null ? null : StrictJson.Deserialize<InventoryEvidenceV1>(input.Original, WireOptions) ?? throw Corrupt(); }
        catch (JsonException) { throw Stale("SOURCE_LINEAGE_CONFLICT"); }
        var revision = input?.Revision ?? 0;
        var reason = Assess(physical, proof, revision, cut.At);
        var owned = reason is null or "POLICY_UNPROVEN" or "PENDING_MISSING_VALUE" or "MISSING_VALUE_BLOCKED";
        var sameRevision = current != null && current.Revision == revision;
        if (sameRevision && !current!.Evidence.AsSpan().SequenceEqual(input?.Original))
            throw Stale("SOURCE_LINEAGE_CONFLICT");
        // 仅允许同一已提交原件由切点外进入切点内。旧准备、到期和撤销不能倒推当前头。
        var qualifiedLater = sameRevision && current!.Effect == null && current.Status == "OWNERSHIP_UNPROVEN" &&
            owned && proof != null && current.ObservedAt < cut.At &&
            (proof.RecordedAt > current.ObservedAt || leaf.OccurredAt > current.ObservedAt);
        var payloadRef = new FulfilmentRefV1("WMS-STOCK-01", Id(target.StockOperation), "1", physical.StockDigest);
        var sourceKey = new { owner = payloadRef.Owner, sourceType = "RECEIPT", sourceId = payloadRef.Id, sourceLineId = Id(part) };
        var core = Sealed(new { kind = "RECEIPT", keyParts = new[] { Id(target.StockOperation), Id(part),
            Id(target.StockRoot), Id(target.Receipt), Id(target.PoLine), Id(target.Schedule), Id(target.Portion) }, payloadRef });
        var coreDigest = core.GetProperty("digest").GetString()!;
        var recordedAt = current == null ? cut.At : JsonSerializer.Deserialize<JsonElement>(current.Envelope).GetProperty("recordedAt").GetDateTimeOffset();
        var source = Sealed(new
        {
            sourceKey.owner, sourceKey.sourceType, sourceKey.sourceId, sourceKey.sourceLineId, sourceVersion = "1",
            leaf.OccurredAt, recordedAt, businessCore = core, transportId = target.Inbound.Id
        }, "bodyDigest");
        var sourceRef = Ref(Owner, Id(part), "1", source);
        var baseUnit = line.Manifest.BaseUomRef.Id;
        var conversion = Sealed(new
        {
            sourceQuantity = target.SourceQuantity, sourceUom = target.Unit, baseQuantity = target.BaseQuantity,
            baseUom = baseUnit, ratio = new { line.Numerator, line.Denominator, basisRef = line.ConversionBasis },
            supportedScale = 12, remainderNumerator = "0"
        }, "conversionDigest");
        var portion = Sealed(new
        {
            portionId = part, sourceFactRef = Ref(payloadRef.Owner, $"{payloadRef.Id}:{part:D}", "1",
                new { payloadRef, line.Manifest, target.StockRoot }), portionVersion = "1",
            ranges = new[] { new { from = "0", to = target.BaseQuantity } },
            sourceQuantity = new { value = target.SourceQuantity, uom = target.Unit }, conversion,
            baseQuantity = new { value = target.BaseQuantity, uom = baseUnit }, allocationRef = leaf.Amount.Domain
        });
        if (current != null && (current.Core != coreDigest || !current.Envelope.AsSpan().SequenceEqual(Bytes(source)) ||
            !current.Portion.AsSpan().SequenceEqual(Bytes(portion)))) throw Stale("SOURCE_LINEAGE_CONFLICT");
        var portionRef = Ref(Owner, "portion/" + Id(part), "1", portion);
        var version = revision.ToString(CultureInfo.InvariantCulture);
        var basisRef = proof == null ? leaf.Amount.Domain : Ref("MAIN-FINANCE", $"ownership/{part:D}", version, proof);
        var snapshotId = $"title/{part:D}/{version}";
        if (qualifiedLater) snapshotId += "/" + cut.At.UtcTicks.ToString(CultureInfo.InvariantCulture);
        else if (sameRevision)
            snapshotId = JsonSerializer.Deserialize<JsonElement>(current!.Ownership).GetProperty("snapshotId").GetString()!;
        var ownership = Sealed(new
        {
            snapshotId, physicalCustodian = Id(line.Input.Destination.WarehouseId),
            legalOwner = owned ? scope.CompanyKey : "UNPROVEN", inventoryOwner = owned ? scope.CompanyKey : "UNPROVEN",
            riskOfLoss = owned ? "BUYER" : "UNPROVEN", inTransitStatus = owned ? "NOT_IN_TRANSIT" : "ARRIVED_PENDING_TRANSFER",
            assetRecognitionState = owned ? "RECOGNIZED" : reason == "OWNERSHIP_CONFLICT" ? "CONFLICT" : "PENDING_EVIDENCE",
            basisRef, basisVersion = basisRef.Version
        });
        var ownershipRef = Ref(Owner, ownership.GetProperty("snapshotId").GetString()!, version, ownership);
        var head = Hash(new { sourceRef, portionRef, ownershipRef, line.Commercial, leaf.ScopeTag, target.Inbound, line.Grant, revision });
        var dimensions = new
        {
            itemKey = leaf.Part.Item, lotKey = line.Input.Dimensions.Lot.LotId,
            revisionKey = line.Input.Dimensions.TechnicalIdentity.RevisionRef?.Id,
            ownershipKey = ownership.GetProperty("inventoryOwner").GetString(), warehouseKey = Id(line.Input.Destination.WarehouseId)
        };
        var poolKey = new { scope.CompanyKey, scope.LedgerKey, scope.SiteKey, dimensions.warehouseKey, dimensions.itemKey,
            dimensions.lotKey, dimensions.revisionKey, dimensions.ownershipKey, baseUom = baseUnit, book.Currency };
        var pool = Hash(poolKey);
        // 已有价值的复看不创建写准备。执行和异键收敛仍须通过原期间门。
        PoolState? heldPool = null;
        if (preparing && current?.Effect != null)
            return Project(null, null, null, null, 0);
        var date = leaf.OccurredAt.UtcDateTime.Date;
        var period = await FiscalPeriodWriteGateV1.ForDateAsync(db, date);
        if (!FiscalPeriodWriteGateV1.Check(period, date).Ok) throw Stale("INV_GATE_PERIOD_NOT_OPEN");
        var periodVersion = await db.Database.SqlQueryRaw<string>("""
            SELECT xmin::text AS "Value" FROM public."Fin_FiscalPeriod" WHERE "Id"={0} AND "TenantId"={1}
            """, period!.Id, Tenant).SingleAsync(ct);
        heldPool = await HoldPool(book.Id, pool, ct);
        var poolVersion = heldPool.Version;
        var expected = new
        {
            sourceVersion = "1", sourceHeadDigest = head, portionVersion = "1",
            portionBalanceVersion = current?.Balance ?? 0, ownershipDigest = ownership.GetProperty("digest"),
            policyVersion = proof?.Policy.Version ?? "UNPROVEN", periodVersion, poolRevision = poolVersion,
            writerEpoch = session.Lease!.Snapshot.Epoch
        };
        var gateKeys = new { sourceKey, policyId = proof?.Policy.Id ?? "UNPROVEN", periodKey = period.Id, poolKey,
            writerKind = "FIN_INV_VALUATION_SHARED" };
        string? operation = null, raw = null, final = null;
        JsonElement? body = null;
        if (current?.Effect == null && (current == null || current.Revision < revision || qualifiedLater))
        {
            operation = "INV-C01";
            body = Command(operation, scope, session.Actor, command, cut.At, new { source, ownership, portion, expected, gateKeys });
        }
        else if (current?.Effect == null && current?.Head == head && reason == null)
        {
            var policy = proof!.Policy;
            var price = proof.EffectivePrice(baseUnit, cut.At)!;
            var value = Decimal(price.UnitValue).Multiply(InventoryDecimal.Parse(target.BaseQuantity, InventoryDecimalProfile.NonNegativeQty12).Value);
            if (value.Scale > 18) throw Stale("CALCULATION_SCALE_EXCEEDED");
            raw = value.ToString();
            final = Amount(value, policy.Scale, policy.Rounding);
            var rounding = new { mode = policy.Rounding, currencyScale = policy.Scale, calculationScale = 18,
                residueRule = "ABS_REMAINDER_DESC_THEN_LAYER_ORDER_THEN_LINE_KEY" };
            var missingValue = proof.Missing?.Wire(proof) ?? new { kind = "PENDING" };
            var provisional = proof.Missing?.Provisional?.Wire(policy.Scale) ?? new { kind = "DISABLED" };
            var basis = Sealed(new
            {
                policyId = policy.Id, policyVersion = policy.Version, policy.Currency, fxRef = (object?)null,
                priceOrCostRef = Ref("MAIN-FINANCE", price.Id, price.Version, new { target, price }),
                policy.AllocationBasis, effectiveAt = leaf.OccurredAt,
                methodBasis = policy.Method == "MOVING_AVERAGE" ? (object)new
                {
                    policy.Method, poolRef = new FulfilmentRefV1(Owner, pool, poolVersion.ToString(CultureInfo.InvariantCulture), heldPool.Digest),
                    expectedPoolRevision = poolVersion, divisionRule = "EXACT_RATIONAL_THEN_QUANTIZE_HALF_EVEN_18",
                    calculationScale = 18, carryRule = "PERSIST_EXACT_NUMERATOR_DENOMINATOR_AND_UNROUNDED_VALUE_DELTA",
                    negativeRule = "BLOCK", missingValue, provisional, rounding
                } : new
                {
                    policy.Method, layerOrder = new[] { "AvailableAt", "OccurredAt", "SourceOwner", "SourceType", "SourceId",
                        "SourceLineId", "SourceVersion", "LayerId" }, negativeRule = "BLOCK",
                    missingValue, provisional, rounding
                }
            }, "basisDigest");
            operation = "INV-C02";
            body = Command(operation, scope, session.Actor, command, cut.At, new { sourceFactRef = sourceRef, portion,
                dimensions, ownership, basis, sourceAmount = new InventoryMoneyV1(raw, policy.Currency, policy.Scale), expected, gateKeys });
        }
        return Project(operation, body, raw, final, poolVersion);

        Frame Project(string? action, JsonElement? request, string? originalAmount, string? roundedAmount, long poolRevision)
        {
            var issue = reason;
            if (action == null && current?.Head != head && issue == null)
                issue = current?.Effect != null ? "CORRECTION_PENDING" : "SOURCE_HEAD_STALE";
            var valuedState = proof?.Missing?.Provisional == null ? "APPLIED" : "PROVISIONAL";
            var state = current?.Effect != null ? issue == null ? valuedState : "CORRECTION_PENDING" :
                issue == null ? "READY" : issue == "MISSING_VALUE_BLOCKED" ? "BLOCKED" : "PENDING";
            var preparation = new InventoryPreparationV1(book.Id, target.Receipt, part, physical.Movement, target.StockRoot,
                leaf.Part.Item, target.BaseQuantity, baseUnit, leaf.OccurredAt, cut.At, state, issue, action, request,
                request.HasValue ? Hash(request.Value.GetProperty("binding")) : null, current?.Effect,
                sourceRef, ownershipRef, portionRef, portion, ownership);
            return new(physical, cut, current, input, proof, head, pool, poolRevision, source, portion, ownership,
                sourceRef, portionRef, ownershipRef, preparation, coreDigest, originalAmount, roundedAmount, heldPool);
        }
    }
}
