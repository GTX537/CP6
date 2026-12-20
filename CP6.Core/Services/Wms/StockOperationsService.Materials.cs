using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

internal sealed record MaterialGrantV1(Guid Claim, Guid Environment, string Mode, FulfilmentRefV1 Grant,
    ReturnStockCodeV1 Unit, ReturnStockUseV1 Use, string ReceiptDigest);
internal sealed record MaterialSpendV1(Guid Claim, Guid Operation, Guid Root, decimal Start, decimal End,
    Guid? Reverses, string Kind, string Owner, string Digest);
internal sealed record MaterialStockCutV1(StockSourceManifestV1 Manifest, StockSourcePageV1[] Pages,
    MaterialGrantV1[] Grants, MaterialSpendV1[] Spends, MaterialReceiptV1[] ConfirmedOperations);
internal sealed record MaterialReceiptV1(Guid Operation, string Kind, string Digest, Guid? OriginalIssue, Guid ClaimId);

public sealed partial class StockOperationsService
{
    private sealed record GrantRow(Guid Claim, byte[] Intent, string Digest);
    private sealed record ReceiptRow(Guid Operation, string Owner, string Digest, byte[] Body, byte[] Intent);

    internal async Task RequireMaterialCut(OperationsAccessV1 access, Guid id, Guid anchor, StockRequestedUseV1 use,
        CancellationToken ct)
    {
        var original = await LoadSourceCut(access, id, anchor, ct);
        await RequireDisclosure(access, original, ct);
        if (original.Manifest.RequestedUse != use) throw StockBirthDisclosureV1.Hidden();
    }

    // 本次捕获的原页仅交回当前事务的调用方。原键重放仍由 LoadSourceCut 排除当前事务。
    internal async Task<MaterialStockCutV1> MaterialCut(OperationsAccessV1 reader, MaterialSourceWindowV1 window,
        StockRequestedUseV1 use, CancellationToken ct)
    {
        if (storage != null || use.DemandRef == null || use.TechnicalRequirementRef == null ||
            restrictions is not IStockRestrictionCutSourceV1) throw MaterialValuesV1.Unavailable();
        var id = Guid.NewGuid();
        var first = await CaptureStockSourceWithinOwnerAsync(reader, new(id, window.Pools, use, 50), ct);
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_stock_posting_v1.source_cuts
            WHERE tenant_id={db.CurrentTenantId} AND actor_id={reader.ActorId} AND cut_id={id}
              AND writer_xid=pg_current_xact_id_if_assigned()
            """).SingleAsync(ct);
        var capture = JsonSerializer.Deserialize<StockSourceCutStoreV1.Capture>(bytes, StockPlanContractV1.Wire)
            ?? throw MaterialValuesV1.Unavailable();
        var pages = new[] { first }.Concat(capture.Cursors.Select(c => capture.Page(c))).ToArray();

        // 逐一核对创建时的 Demand、技术要求与用途。不能把同池的其他 Claim 归到本义务。
        var tenant = db.CurrentTenantId;
        var grants = await db.Database.SqlQuery<GrantRow>($"""
            SELECT a.subject_id AS "Claim",a.original_intent AS "Intent",e.result_digest AS "Digest"
            FROM cp6_stock_posting_v1.action_results a
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            JOIN cp6_stock_posting_v1.source_cuts c ON c.tenant_id=e.tenant_id AND c.actor_id={reader.ActorId} AND c.cut_id={id}
            WHERE a.tenant_id={tenant} AND e.write_kind='CLAIM_CREATE'
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,c.stock_snapshot)
              AND convert_from(a.original_intent,'UTF8')::jsonb->'request'->'input'->'requestedUse'->'demandRef'->>'id'={use.DemandRef.Id}
            ORDER BY a.subject_id
            """).ToArrayAsync(ct);
        var bound = grants.Select(g =>
        {
            using var original = JsonDocument.Parse(g.Intent);
            var input = original.RootElement.GetProperty("request").GetProperty("input");
            return new MaterialGrantV1(g.Claim, original.RootElement.GetProperty("environment").GetGuid(),
                original.RootElement.GetProperty("mode").GetString()!,
                input.GetProperty("sourceGrantRef").Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json)!,
                input.GetProperty("baseUomRef").Deserialize<ReturnStockCodeV1>(RmaFormalStoreV1.Json)!,
                input.GetProperty("requestedUse").Deserialize<ReturnStockUseV1>(RmaFormalStoreV1.Json)!, g.Digest);
        }).ToArray();
        var claims = bound.Select(g => g.Claim).ToArray();
        var spends = await db.Database.SqlQuery<MaterialSpendV1>($"""
            SELECT s.claim_id AS "Claim",s.terminal_id AS "Operation",s.root_id AS "Root",s.range_from AS "Start",
                s.range_to AS "End",s.reverses_issue AS "Reverses",e.write_kind AS "Kind",
                e.terminal_owner AS "Owner",e.result_digest AS "Digest"
            FROM cp6_stock_posting_v1.claim_spends s
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            JOIN cp6_stock_posting_v1.source_cuts c ON c.tenant_id=e.tenant_id AND c.actor_id={reader.ActorId} AND c.cut_id={id}
            WHERE s.tenant_id={tenant} AND s.claim_id=ANY({claims})
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,c.stock_snapshot)
            ORDER BY s.terminal_id,s.root_id,s.range_from
            """).ToArrayAsync(ct);
        // 反向核对同一需求已发生的所有数量原件，不能只相信请求方给出的操作目录。
        var movements = window.Pages.SelectMany(p => p.Movements).Select(m => m.OperationId)
            .Concat(spends.Select(s => s.Operation)).Distinct().ToArray();
        var receipts = await db.Database.SqlQuery<ReceiptRow>($"""
            SELECT r.terminal_id AS "Operation",r.owner AS "Owner",e.result_digest AS "Digest",
                r.body AS "Body",r.original_intent AS "Intent"
            FROM cp6_stock_posting_v1.results r
            JOIN cp6_stock_posting_v1.executions e ON e.tenant_id=r.tenant_id AND e.terminal_owner=r.owner AND e.terminal_id=r.terminal_id
            JOIN cp6_stock_posting_v1.source_cuts c ON c.tenant_id=e.tenant_id AND c.actor_id={reader.ActorId} AND c.cut_id={id}
            WHERE r.tenant_id={tenant} AND r.owner='WMS-STOCK-01'
              AND (r.terminal_id=ANY({movements}) OR
                convert_from(r.original_intent,'UTF8')::jsonb->'request'->'use'->'demandRef'->>'id'={use.DemandRef.Id})
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,c.stock_snapshot)
            """).ToArrayAsync(ct);
        var confirmed = new List<MaterialReceiptV1>();
        foreach (var row in receipts)
        {
            using var original = JsonDocument.Parse(row.Intent);
            var root = original.RootElement;
            var response = JsonSerializer.Deserialize<ReturnStockResponseV1>(row.Body, RmaFormalStoreV1.Json);
            if (response?.OperationId != row.Operation || response.Status != "SUCCEEDED" ||
                RmaFormalStoreV1.Digest(response) != row.Digest || !root.TryGetProperty("environment", out var environment) ||
                environment.GetGuid() != window.EnvironmentId || root.GetProperty("mode").GetString() != window.Mode) continue;
            if (root.TryGetProperty("claimCorrection", out var correction))
            {
                var restore = correction.Deserialize<StockClaimCorrectionV1>(RmaFormalStoreV1.Json);
                if (restore != null && claims.Contains(restore.Claim))
                    confirmed.Add(new(row.Operation,"CORRECTION",row.Digest,restore.OriginalOperation,restore.Claim));
                continue;
            }
            if (!root.TryGetProperty("request", out var request) || !request.TryGetProperty("use", out var used)) continue;
            var basis = used.Deserialize<ReturnStockUseV1>(RmaFormalStoreV1.Json);
            if (basis?.DemandRef != use.DemandRef || basis.TechnicalRequirementRef != use.TechnicalRequirementRef ||
                basis.PurposeRef != use.PurposeRef) continue;
            var data = request.GetProperty("data");
            Guid? issue = null;
            if (data.TryGetProperty("originalMovementRef", out var reference) && reference.ValueKind == JsonValueKind.Object &&
                reference.GetProperty("owner").GetString() == row.Owner && reference.GetProperty("version").GetString() == "1" &&
                Guid.TryParse(reference.GetProperty("id").GetString(), out var operation)) issue = operation;
            var claimIds = root.GetProperty("lines").EnumerateArray()
                .SelectMany(line => line.GetProperty("claims").EnumerateArray())
                .Select(c => c.GetProperty("claimId").GetGuid()).Distinct().ToArray();
            if (claimIds is [var claimId] && claims.Contains(claimId))
                confirmed.Add(new(row.Operation, data.GetProperty("kind").GetString()!, row.Digest, issue, claimId));
        }
        return new(first.Manifest, pages, bound, spends, confirmed.OrderBy(x => x.Operation).ToArray());
    }
}
