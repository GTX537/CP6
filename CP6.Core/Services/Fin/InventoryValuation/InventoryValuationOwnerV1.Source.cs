using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

public sealed partial class InventoryValuationOwnerV1
{
    private sealed record Physical(InventoryReceiptLineV1 Line, InboundOriginalResultV1 Inbound,
        ReceiptEvidenceTargetV1 Target, Guid Movement, InventoryScopeV1 Scope, string StockDigest);
    private sealed record Leg(Guid Root, string Line, Guid Movement, long? Occurred, decimal Quantity, decimal Start,
        decimal End, byte[] Dimensions, string ResultDigest, bool Reversed);

    private async Task<Physical> HoldSource(Session session, ManufacturingFinanceScopeV1.LedgerRow book,
        Guid receipt, Guid part, CancellationToken ct)
    {
        var reader = session.Reader;
        var held = await purchase.HoldReceiptForAdmissionAsync(reader, fence, session.Lease!, receipt, ct);
        var posted = await inbound.HoldPostedPurchaseForAdmissionAsync(reader, purchase, held, ct);
        if (posted is not { Status: "POSTED", RequestRef: { } request, ReceiptNo.Length: > 0,
            StockResult: { Status: "SUCCEEDED", Simulation: false, CommitKnowledge: "COMMITTED",
                QuantitySourceContract: "STK-QUANTITY-SOURCE/1", Result: { } result } stock } ||
            result.Receipt.Owner != "WMS-STOCK-01" || result.Receipt.Version != "1" ||
            !Guid.TryParse(result.Receipt.Id, out var operation) || operation != stock.OperationId) throw Hidden();
        var line = await purchase.InventoryLine(held, reader, part, posted, ct);
        var leaf = line.Leaf;
        if (line.Commercial.Legal != book.LegalEntityKey || line.Commercial.Currency != book.Currency ||
            leaf.StockOperation != operation || leaf.ReceiptId != receipt || leaf.Part.Id != part ||
            leaf.Amount.PhysicalRoot == null || leaf.Scope.Excluded.Length != 0) throw Hidden();

        // Stock 过账原件已走普通披露。逐叶联接唯一执行、原根、物理腿和实际发生刻度，
        // 不能把 RelatedMovementIds 的顺序、总量或同一 SKU 当成行映射。
        var snapshot = (await StockCommittedCutV1.Capture(db, ct)).For(db);
        var rows = await db.Database.SqlQuery<Leg>($"""
            SELECT i.root_id AS "Root",i.line_key AS "Line",l.movement_id AS "Movement",
              f.effective_utc_ticks AS "Occurred",l.delta AS "Quantity",r.range_from AS "Start",r.range_to AS "End",
              i.dimensions AS "Dimensions",e.result_digest AS "ResultDigest",
              EXISTS (SELECT FROM cp6_stock_posting_v1.line_effects x WHERE x.tenant_id=e.tenant_id
                AND x.reverses_owner=e.terminal_owner AND x.reverses_id=e.terminal_id AND x.reverses_line_key=i.line_key) AS "Reversed"
            FROM cp6_stock_posting_v1.executions e
            JOIN cp6_stock_posting_v1.root_identities i USING(tenant_id,terminal_owner,terminal_id)
            JOIN cp6_stock_posting_v1.line_effects f USING(tenant_id,terminal_owner,terminal_id,line_key)
            JOIN cp6_stock_posting_v1.legs l ON (l.tenant_id,l.terminal_owner,l.terminal_id,l.line_key)=
              (i.tenant_id,i.terminal_owner,i.terminal_id,i.line_key) AND l.ordinal=1 AND l.kind='LOCATION'
            JOIN cp6_stock_posting_v1.root_legs r ON (r.tenant_id,r.terminal_owner,r.terminal_id,r.line_key,r.root_id,r.ordinal)=
              (i.tenant_id,i.terminal_owner,i.terminal_id,i.line_key,i.root_id,l.ordinal)
            WHERE e.tenant_id={Tenant} AND e.terminal_owner='WMS-STOCK-01' AND e.terminal_id={operation}
              AND e.producer='PUR_GR' AND e.execution_key={stock.Locator.ExecutionKey} AND e.write_kind='POSTING'
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned() AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
              AND f.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned() AND pg_visible_in_snapshot(f.writer_xid,{snapshot}::pg_snapshot)
            """).ToArrayAsync(ct);
        var digest = RmaFormalStoreV1.Digest(stock);
        if (rows.Length != result.Roots.Length || rows.Select(r => r.Root).Distinct().Count() != rows.Length ||
            rows.Select(r => r.Movement).Distinct().Count() != rows.Length ||
            !rows.Select(r => r.Movement).ToHashSet().SetEquals(result.RelatedMovementIds) ||
            rows.Any(r => !Guid.TryParse(r.Line, out var id) || r.ResultDigest != digest ||
                !result.Roots.Any(x => x.RootId == r.Root && Guid.TryParse(x.LineKey, out var key) && key == id &&
                    r.Start == 0 && r.End == r.Quantity && r.Quantity == InboundReceiptContractV1.Quantity(x.Quantity))))
            throw Stale("SOURCE_LINEAGE_CONFLICT");
        var leg = rows.SingleOrDefault(r => Guid.Parse(r.Line) == part) ?? throw Hidden();
        var root = result.Roots.Single(r => r.RootId == leg.Root);
        if (leg.Root != leaf.Amount.PhysicalRoot || leg.Occurred != leaf.OccurredAt.UtcTicks || leg.Reversed ||
            JsonSerializer.Deserialize<ReturnStockDimensionsV1>(leg.Dimensions, RmaFormalStoreV1.Json) != line.Input.Dimensions ||
            leg.Quantity != InboundReceiptContractV1.Quantity(leaf.Amount.EffectiveQuantity) ||
            leg.Quantity != InboundReceiptContractV1.Quantity(line.Manifest.BaseQuantity))
            throw Stale("SOURCE_LINEAGE_CONFLICT");
        var movement = await db.StockTransactions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == leg.Movement &&
            x.TenantId == Tenant && !x.IsDeleted, ct) ?? throw Hidden();
        if (!StockFinBridge.IsSourcePosting(movement) || Guid.Parse(movement.RelatedNo!) != operation ||
            movement.ProductCd != leaf.Part.Item || movement.Qty != leg.Quantity || movement.UnitCd != line.Manifest.BaseUomRef.Id ||
            movement.TxnType != "IN") throw Stale("SOURCE_LINEAGE_CONFLICT");
        await RequireBook(session, book, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_advisory_xact_lock(hashtextextended('FIN-INV-INPUT/'||{Tenant}::text||'/'||{part}::text,0))
            """, ct);
        var target = new ReceiptEvidenceTargetV1(Tenant, fence.EnvironmentId, book.Id, receipt, part,
            line.Commercial.Revision, leaf.Part.PoLineId, leaf.Part.ScheduleId, leaf.Part.PortionId, operation, root.RootId,
            request, leaf.Part.Domain, leaf.Part.Quantity, leaf.Part.Unit.Id, root.Quantity);
        return new(line, posted, target, leg.Movement, new(Id(Tenant), book.LegalEntityKey, book.LedgerKey, leaf.Site), digest);
    }

    internal sealed record Input(long Revision, byte[] Original, bool WithinCut);
    private Task<Input?> Latest(ReceiptEvidenceTargetV1 target, Cut cut, CancellationToken ct) =>
        CommittedInput(target.Environment, target.Ledger, target.Receipt, target.Part, cut.Snapshot, ct);

    internal Task<Input?> CommittedInput(Guid environment, Guid ledger, Guid receipt, Guid part, string snapshot, CancellationToken ct) =>
        db.Database.SqlQuery<Input>($"""
            SELECT revision AS "Revision",original AS "Original",
              pg_visible_in_snapshot(writer_xid,{snapshot}::pg_snapshot) AS "WithinCut"
            FROM cp6_fin_inv_v1.inputs
            WHERE tenant_id={Tenant} AND environment_id={environment} AND ledger_id={ledger}
              AND receipt_id={receipt} AND part_id={part}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    private static string? Assess(Physical physical, InventoryEvidenceV1? input, long revision, DateTimeOffset at)
    {
        if (input == null) return "OWNERSHIP_UNPROVEN";
        if (!Matches(input.Target, physical.Target)) throw Stale("SOURCE_LINEAGE_CONFLICT");
        if (input.Revision != revision || input.CurrentRevision != revision) return "SOURCE_HEAD_STALE";
        var occurred = physical.Line.Leaf.OccurredAt;
        if (input.RecordedAt > at || input.EffectiveFrom > occurred || input.ExpiresAt <= at ||
            input.ExpiresAt <= occurred || input.Qualification != "QUALIFIED" || occurred > at)
            return "OWNERSHIP_UNPROVEN";
        var known = input.Transfers.Where(t => t.OccurredAt <= occurred).ToArray();
        if (known.Length > 1) return "OWNERSHIP_CONFLICT";
        if (known is not [var title] || title.Revoked || title.LegalOwner != physical.Scope.CompanyKey ||
            title.InventoryOwner != physical.Scope.CompanyKey || title.Risk != "BUYER") return "OWNERSHIP_UNPROVEN";
        var policy = input.Policy;
        if (!IsId(policy.Id) || !IsId(policy.Version) || policy.Approval != "APPROVED" ||
            policy.Currency != physical.Line.Commercial.Currency || policy.Scale is < 0 or > 8 ||
            policy.Rounding is not ("HALF_EVEN" or "HALF_UP") || policy.Method is not ("FIFO" or "MOVING_AVERAGE") ||
            policy.AllocationBasis != "EXPLICIT_LINE") return "POLICY_UNPROVEN";
        if (input.Missing is { } missing)
        {
            if (missing.Kind is "BLOCK" or "PENDING" && missing.Provisional == null && missing.Zero == null)
                return missing.Kind == "BLOCK" ? "MISSING_VALUE_BLOCKED" : "PENDING_MISSING_VALUE";
            return input.EffectivePrice(physical.Line.Manifest.BaseUomRef.Id, at) == null ? "POLICY_UNPROVEN" : null;
        }
        if (input.Price is not { Approval: "APPROVED" } price || !IsId(price.Id) || !IsId(price.Version) ||
            price.Currency != policy.Currency || price.Unit != physical.Line.Manifest.BaseUomRef.Id)
            return "PENDING_MISSING_VALUE";
        try
        {
            if (Decimal(price.UnitValue).Coefficient.Sign <= 0) return "PENDING_MISSING_VALUE";
        }
        catch (FormatException) { return "PENDING_MISSING_VALUE"; }
        return null;
    }

    internal static bool Matches(ReceiptEvidenceTargetV1 input, ReceiptEvidenceTargetV1 original)
    {
        // 既有 Owner 的引用可能保存成大写 UUID。只规范化 UUID，不放宽来源名、版本或摘要。
        static bool Same(FulfilmentRefV1? left, FulfilmentRefV1 right) =>
            left != null && IsId(left.Owner) && left.Owner == right.Owner && IsId(left.Version) &&
            left.Version == right.Version && left.Digest is { Length: 64 } && left.Digest == right.Digest &&
            Guid.TryParse(left.Id, out var a) && a != Guid.Empty && Guid.TryParse(right.Id, out var b) && a == b;
        return Same(input.Inbound, original.Inbound) && Same(input.Domain, original.Domain) &&
            input with { Inbound = original.Inbound, Domain = original.Domain } == original;
    }
}
