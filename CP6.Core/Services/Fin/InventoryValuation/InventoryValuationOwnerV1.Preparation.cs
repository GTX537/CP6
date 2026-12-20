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
        string Head, long Balance, Guid? Effect);
    private sealed record Frame(Physical Physical, Cut Cut, Current? Current, Input? Input, InventoryEvidenceV1? Evidence,
        string Head, string Pool, long PoolVersion, JsonElement Source, JsonElement Portion, JsonElement Ownership,
        FulfilmentRefV1 SourceRef, FulfilmentRefV1 PortionRef, FulfilmentRefV1 OwnershipRef,
        InventoryPreparationV1 Preparation, string Core, string? Raw, string? Final);

    private async Task<Frame> Resolve(Session session, ManufacturingFinanceScopeV1.LedgerRow book, Physical physical,
        Cut cut, Guid command, CancellationToken ct)
    {
        var target = physical.Target;
        var part = target.Part;
        var line = physical.Line;
        var leaf = line.Leaf;
        var scope = physical.Scope;
        var current = await db.Database.SqlQuery<Current>($"""
            SELECT s.envelope AS "Envelope",s.portion AS "Portion",s.core_digest AS "Core",h.revision AS "Revision",
              h.head_digest AS "Head",h.balance_version AS "Balance",e.effect_id AS "Effect"
            FROM cp6_fin_inv_v1.sources s JOIN cp6_fin_inv_v1.current_heads h USING(tenant_id,ledger_id,part_id)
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
        var owned = reason is null or "POLICY_UNPROVEN" or "PENDING_MISSING_VALUE";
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
        var ownership = Sealed(new
        {
            snapshotId = $"title/{part:D}/{version}", physicalCustodian = Id(line.Input.Destination.WarehouseId),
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
        var date = leaf.OccurredAt.UtcDateTime.Date;
        var period = await FiscalPeriodWriteGateV1.ForDateAsync(db, date);
        if (!FiscalPeriodWriteGateV1.Check(period, date).Ok) throw Stale("INV_GATE_PERIOD_NOT_OPEN");
        var periodVersion = await db.Database.SqlQueryRaw<string>("""
            SELECT xmin::text AS "Value" FROM public."Fin_FiscalPeriod" WHERE "Id"={0} AND "TenantId"={1}
            """, period!.Id, Tenant).SingleAsync(ct);
        var poolVersion = await db.Database.SqlQuery<long>($"""
            SELECT coalesce(max(pool_revision),0) AS "Value" FROM cp6_fin_inv_v1.effects
            WHERE tenant_id={Tenant} AND ledger_id={book.Id} AND pool_key={pool}
            """).SingleAsync(ct);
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
        if (current?.Effect == null && (current == null || current.Revision < revision))
        {
            operation = "INV-C01";
            body = Command(operation, scope, session.Actor, command, cut.At, new { source, ownership, portion, expected, gateKeys });
        }
        else if (current?.Effect == null && current?.Head == head && reason == null)
        {
            var policy = proof!.Policy;
            var price = proof.Price!;
            var value = Decimal(price.UnitValue).Multiply(InventoryDecimal.Parse(target.BaseQuantity, InventoryDecimalProfile.NonNegativeQty12).Value);
            if (value.Scale > 18) throw Stale("CALCULATION_SCALE_EXCEEDED");
            raw = value.ToString();
            final = Amount(value, policy.Scale, policy.Rounding);
            var basis = Sealed(new
            {
                policyId = policy.Id, policyVersion = policy.Version, policy.Currency, fxRef = (object?)null,
                priceOrCostRef = Ref("MAIN-FINANCE", price.Id, price.Version, new { target, price }),
                policy.AllocationBasis, effectiveAt = leaf.OccurredAt,
                methodBasis = new
                {
                    policy.Method, layerOrder = new[] { "AvailableAt", "OccurredAt", "SourceOwner", "SourceType", "SourceId",
                        "SourceLineId", "SourceVersion", "LayerId" }, negativeRule = "BLOCK",
                    missingValue = new { kind = "PENDING" }, provisional = new { kind = "DISABLED" },
                    rounding = new { mode = policy.Rounding, currencyScale = policy.Scale, calculationScale = 18,
                        residueRule = "ABS_REMAINDER_DESC_THEN_LAYER_ORDER_THEN_LINE_KEY" }
                }
            }, "basisDigest");
            operation = "INV-C02";
            body = Command(operation, scope, session.Actor, command, cut.At, new { sourceFactRef = sourceRef, portion,
                dimensions, ownership, basis, sourceAmount = new InventoryMoneyV1(raw, policy.Currency, policy.Scale), expected, gateKeys });
        }
        else if (current?.Head != head) reason = "CORRECTION_PENDING";
        var preparation = new InventoryPreparationV1(book.Id, target.Receipt, part, physical.Movement, target.StockRoot,
            leaf.Part.Item, target.BaseQuantity, baseUnit, leaf.OccurredAt, cut.At,
            current?.Effect != null ? reason == null ? "APPLIED" : "CORRECTION_PENDING" : reason == null ? "READY" : "PENDING",
            reason, operation, body, body.HasValue ? Hash(body.Value.GetProperty("binding")) : null, current?.Effect,
            sourceRef, ownershipRef, portionRef);
        return new(physical, cut, current, input, proof, head, pool, poolVersion, source, portion, ownership,
            sourceRef, portionRef, ownershipRef, preparation, coreDigest, raw, final);
    }
}
