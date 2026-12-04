using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace CP6.Core.Services.Wms.StockKernel;

// 来源 Owner 给出准确 part、版本与永久根坐标的对应。未登记的旧接收资料沿用原质量合同。
public sealed record StockReceiptQualityBindingV1(QualityMappedLocatorV1 Locator, ReturnStockWireSourceV1 Source,
    Guid DomainRootId, UomProfileRefV1 Unit, string ExpectedContext, QualityPolicyRefV1 Policy, long Catalog);

public sealed class StockReceiptQualityV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 scope,
    QualitySpecificationRuntimeV1 runtime) : IQualityConsumerResultSourceV1
{
    internal const string ConsumerName = "WMS_STOCK_RECEIPT";
    public string Consumer => ConsumerName;
    public string EffectContract => "QA-POL-01/R1";

    internal static QualityFinalRequestV1 Request(StockRmaPlanV1 plan, StockRmaLineV1 item)
    {
        var binding = item.Source.QualityPosting ?? throw RmaFormalStoreV1.Error("QAP_SOURCE_UNAVAILABLE");
        var line = item.Line;
        if (binding.DomainRootId == Guid.Empty || item.Spans.Length == 0 || item.Spans.Any(s => s.RootId != binding.DomainRootId) ||
            binding.Locator == null || string.IsNullOrWhiteSpace(binding.Locator.PartKey) ||
            binding.Source == null || string.IsNullOrWhiteSpace(binding.Source.Producer))
            throw RmaFormalStoreV1.Error("EFFECT_MAPPING_INCOMPLETE");
        var effect = new QualityEffectIdentityV1(ConsumerName, plan.Id.ToString("D"), "PHYSICAL_RECEIPT",
            binding.Source, binding.Locator.PartKey);
        var local = line.Input.Ranges.Select(r => new QualityRangeV1(r.From, r.To)).ToArray();
        var business = RmaFormalStoreV1.Digest(new { plan.Preparation.FrozenIntentRef, Line = line.Reference,
            RegisteredSource = item.Source.Reference, binding.Source, binding.Locator.PartKey, binding.DomainRootId });
        return new(binding.Locator, effect, local, binding.ExpectedContext, binding.Policy, binding.Catalog, business);
    }

    private bool Matches(CP6Context context, Guid environment, string mode, QualityEffectIdentityV1 effect) =>
        ReferenceEquals(db, context) && scope.Owns(db) && owner.Owns(db) && db.CurrentTenantId != Guid.Empty &&
        db.Database.CurrentTransaction?.GetDbTransaction() is NpgsqlTransaction tx &&
        ReferenceEquals(tx.Connection, db.Database.GetDbConnection()) && environment == scope.EnvironmentId &&
        mode == runtime.EvidenceMode && effect.Consumer == ConsumerName && effect.Kind == "PHYSICAL_RECEIPT";

    private async Task<(StockRmaPlanV1 Plan, StockRmaLineV1 Line)?> Original(QualityEffectIdentityV1 effect, CancellationToken ct)
    {
        if (!Guid.TryParseExact(effect.OwnerIntentKey, "D", out var id)) return null;
        var body = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_stock_return_v1.plans WHERE tenant_id={db.CurrentTenantId} AND plan_id={id}
            """).SingleOrDefaultAsync(ct);
        if (body == null) return null;
        var plan = JsonSerializer.Deserialize<StockRmaPlanV1>(body, RmaFormalStoreV1.Json)!;
        var matches = plan.Lines.Where(i => i.Source.QualityPosting is { } q && q.Source == effect.Source &&
            q.Locator.PartKey == effect.PartKey).Take(2).ToArray();
        return matches.Length == 1 && Request(plan, matches[0]).Effect == effect ? (plan, matches[0]) : null;
    }

    public async Task<bool> HoldEffectWriterAsync(CP6Context context, Guid actor, Guid environment, string mode,
        QualityEffectIdentityV1 effect, CancellationToken ct)
    {
        if (!Matches(context, environment, mode, effect)) return false;
        var authority = await owner.AuthorityAsync(OperationsOwnerV1.Receipt, "post", ct);
        if (authority.Source.SubjectId != actor || await Original(effect, ct) is not { } item) return false;
        var access = new OperationsAccessV1(db, owner, authority);
        var line = item.Line;
        await access.RequireStockKey(line.Line.Location.WarehouseCode, line.Line.Location.LocationCode,
            line.Source.ProductCode, line.Source.LotCode, true, ct);
        return true;
    }

    private sealed record RootRow(Guid Root, decimal Start, decimal End, Guid Movement);

    public async Task<QualityConsumerResultCutV1?> ReadAuthorizedResultAsync(CP6Context context, Guid actor, Guid environment,
        string mode, QualityEffectIdentityV1 effect, CancellationToken ct)
    {
        if (!Matches(context, environment, mode, effect)) return null;
        var authority = await owner.AuthorityAsync(OperationsOwnerV1.Stock, "query", ct);
        if (authority.Source.SubjectId != actor || await Original(effect, ct) is not { } item) return null;
        var access = new OperationsAccessV1(db, owner, authority);
        var receipts = await access.SourceAsync(OperationsOwnerV1.Receipt, ct);
        var key = item.Line.Line.Input.LineId.ToString("N");
        var plan = item.Plan.Id;
        var rows = await db.Database.SqlQuery<RootRow>($"""
            SELECT root_id AS "Root",range_from AS "Start",range_to AS "End",movement_id AS "Movement"
              FROM cp6_stock_return_v1.root_receipts WHERE tenant_id={db.CurrentTenantId} AND plan_id={plan}
                AND replace(lower(line_key),'-','')={key} ORDER BY ordinal
            """).ToListAsync(ct);
        var binding = item.Line.Source.QualityPosting!;
        if (rows.Count == 0 || rows.Any(r => r.Root != binding.DomainRootId) ||
            rows.Any(r => r.Movement != rows[0].Movement)) return null;
        var resultBody = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_stock_return_v1.operations WHERE tenant_id={db.CurrentTenantId} AND plan_id={plan}
            """).SingleOrDefaultAsync(ct);
        if (resultBody == null) return null;
        var response = JsonSerializer.Deserialize<ReturnStockResponseV1>(resultBody, RmaFormalStoreV1.Json)!;
        var movementId = rows[0].Movement;
        var movement = await access.InventoryTransactions().SingleOrDefaultAsync(t => t.Id == movementId, ct);
        if (response.Status != "SUCCEEDED" || response.Result == null || !response.Result.RelatedMovementIds.Contains(movementId) ||
            movement?.RelatedType != "INBOUND-RMA" || movement.RelatedNo == null || movement.Qty != rows.Sum(r => r.End - r.Start))
            return null;
        await receipts.RequireReceipt(movement.RelatedNo, ct);
        var index = Array.IndexOf(response.Result.RelatedMovementIds, movementId);
        var detail = await db.InboundReceiptDetails.AsNoTracking().SingleOrDefaultAsync(d => d.ReceiptNo == movement.RelatedNo &&
            d.StockTxnNo == movement.TxnNo && d.LineNo == index + 1, ct);
        var line = item.Line.Line;
        if (detail == null || detail.ReceivedQty != movement.Qty || detail.UnitCd != item.Line.Source.Dimensions.BaseUomRef.Id ||
            detail.LocationCd != line.Location.LocationCode ||
            !await access.TransferLocations().AnyAsync(l => l.Id == line.Location.LocationId, ct)) return null;
        var pools = await StockMovementSequenceV1.Entries(db, [movementId], ct);
        if (pools.Length != 1 || !await access.InventoryStocks().AnyAsync(s => s.Id == pools[0].PoolId, ct)) return null;
        var request = Request(item.Plan, item.Line);
        var canonical = rows.Select(r => new QualityRangeV1(QualityEffectCoordinatesV1.Text(r.Start),
            QualityEffectCoordinatesV1.Text(r.End))).ToArray();
        var proof = new QualityConsumerProofV1(effect, request.BusinessDigest, binding.Unit,
            line.Input.Ranges.Select(r => new QualityRangeV1(r.From, r.To)).ToArray(), canonical,
            [new(ConsumerName, movementId, response.OperationId.ToString("D"), MainOwnerOperationJournalV1.Digest(resultBody))]);
        return new(proof, db.Database.CurrentTransaction!, db.CurrentTenantId, environment, mode);
    }
}
