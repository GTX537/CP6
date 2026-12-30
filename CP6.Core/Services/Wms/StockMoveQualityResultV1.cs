using System.Globalization;
using System.Numerics;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Core.Services.Wms;

// 从原命令的库存结果和实际双腿取证。入腿只证明守恒，使用量只取出腿。
internal static class StockMoveQualityResultV1
{
    private sealed record Posted(Guid Intent, byte[] Body, byte[] Original, string Producer, string ExecutionKey);
    private sealed record Admission(StockMoveKeyV1 Key, StockMoveAdmissionV1.QualityBasis[] Quality,
        StockMoveQualityUseV1 QualityUse);
    private sealed record Frozen(ReturnStockPlanRefV1 Intent, Guid Environment, string Mode, Guid? Sandbox,
        ReturnStockPlanRequestV1 Request, ReturnStockManifestV1 Manifest, FulfilmentRefV1 Authority,
        StockPostingLineAuthorityV1[] Lines, StockCapacityProofV1 CapacityGroup, Admission MoveAdmission);
    private sealed record Leg(string Line, int Ordinal, string Kind, decimal Delta, string Unit, Guid? Movement, byte[] Body);
    private sealed record Span(string Line, int Ordinal, Guid Root, decimal Start, decimal End, string Account);

    internal static async Task<QualityConsumerProofV1?> Read(CP6Context db, OperationsAccessV1 reader, Guid command,
        StockPostingOriginalV1 original, StockIqcNoticeV1 notice, StockIqcResultV1 application,
        QualityEffectIdentityV1 effect, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<Posted>($"""
            SELECT r.intent_id AS "Intent", r.body AS "Body", r.original_intent AS "Original",
                   e.producer AS "Producer", e.execution_key AS "ExecutionKey"
            FROM cp6_stock_posting_v1.results r JOIN cp6_stock_posting_v1.executions e
              ON (r.tenant_id,r.owner,r.terminal_id)=(e.tenant_id,e.terminal_owner,e.terminal_id)
            WHERE r.tenant_id={db.CurrentTenantId} AND r.owner={original.Owner} AND r.terminal_id={original.Id}
              AND r.command_id={command} AND r.actor_id={reader.ActorId} AND e.write_kind='POSTING'
              AND e.result_digest={original.Digest}
            """).SingleOrDefaultAsync(ct);
        if (row == null || JsonSerializer.Deserialize<ReturnStockResponseV1>(row.Body, RmaFormalStoreV1.Json) is not
            { Status: "SUCCEEDED", CommitKnowledge: "COMMITTED", Simulation: false, ResultCode: "APPLIED",
              QuantitySourceContract: "STK-QUANTITY-SOURCE/1", Result: { } result } response ||
            response.OperationId != original.Id || Digest(response) != original.Digest ||
            response.Locator != new ReturnStockLocatorV1(row.Producer, row.ExecutionKey, command) ||
            result.Receipt != new ReturnStockReceiptRefV1(original.Owner, original.Id.ToString("D"), "1") ||
            result.RelatedMovementIds is not { Length: > 0 } || result.Roots is not { Length: > 0 } ||
            JsonSerializer.Deserialize<Frozen>(row.Original, RmaFormalStoreV1.Json) is not
            { Mode: "REAL", Sandbox: null, Manifest.PostingKind: "MOVE", Request.Use.Action: "MOVE",
              Lines.Length: > 0, Intent: { } intent, CapacityGroup: { } capacity,
              MoveAdmission: { Key: { Registration: { Kind: "MOVE", Operation: "MOVE" } registration } key,
                  Quality: { Length: > 0 } quality, QualityUse: { Conversions: not null } use } } frozen)
            return null;
        var task = notice.Task;
        var canonical = new StockSourceCanonicalV1(row.Producer, row.ExecutionKey);
        if (row.Intent != intent.Id || use.Command != command || registration.Intent != intent ||
            key.Tenant != db.CurrentTenantId || key.Actor != reader.ActorId || key.Mode != "REAL" || key.Sandbox != null ||
            key.Environment != task.Environment || frozen.Environment != task.Environment || registration.Canonical != canonical ||
            registration.Scope != frozen.Manifest.Scope || registration.Approval != frozen.Authority ||
            key.CapacityDigest != CapacityOccupancyStoreV1.GroupDigest(capacity)) return null;
        var conversions = new Dictionary<FulfilmentRefV1, StockPostingConversionV1>();
        foreach (var item in use.Conversions)
        {
            if (!BigInteger.TryParse(item.Numerator, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ||
                !BigInteger.TryParse(item.Denominator, NumberStyles.None, CultureInfo.InvariantCulture, out var d) ||
                !conversions.TryAdd(item.Key, new(item.From, item.To, n, d))) return null;
        }
        var plan = new StockPostingAuthorityV1(new(key.Tenant, key.Actor, key.Environment, key.Mode, db.Database.CurrentTransaction!),
            intent, canonical, frozen.Manifest, frozen.Request, frozen.Authority, frozen.Lines, conversions, use.Alias, use.CapacityGroup);
        if (StockMoveBatchV1.PlanDigest(plan) != key.PlanDigest) return null;
        var address = StockPostingProviderV1.ValidateOriginal(db, reader, registration.Transport.Producer, intent, plan);
        if (address.Transport != registration.Transport || address.BusinessDigest != result.SemanticDigest ||
            !quality.Select(q => q.Root).Order().SequenceEqual(address.RootIds!.Order()) ||
            quality.SingleOrDefault(q => q.Root == task.StockRoot) is not { } basis || basis.TaskId != task.Id ||
            basis.Part != task.Part || basis.MappingDigest != QualityPolicyRules.Digest(task.Context.Mapping) ||
            basis.DecisionDigest != IqcEvidenceV1.Digest(notice.Decision)) return null;
        var effects = StockPostingLegsV1.Plan(plan.Manifest, plan.Request, conversions);
        var lines = frozen.Lines.ToDictionary(l => l.LineKey, StringComparer.Ordinal);
        var wire = IqcQualityNoticeV1.Wire(notice.Decision.Reference);
        if (effects.Any(e => e.From.Kind != "LOCATION" || e.To.Kind != "LOCATION" ||
            e.Spans.Length == 0 || lines[e.LineKey].QualityState != "RELEASED" ||
            e.Spans.Any(s => s.RootId == task.StockRoot) &&
            !InboundReceiptContractV1.SameReference(wire, lines[e.LineKey].QualityDecision))) return null;

        var legs = await db.Database.SqlQuery<Leg>($"""
            SELECT line_key AS "Line",ordinal::int AS "Ordinal",kind AS "Kind",delta AS "Delta",
                unit_digest AS "Unit",movement_id AS "Movement",body AS "Body"
            FROM cp6_stock_posting_v1.legs WHERE tenant_id={db.CurrentTenantId}
              AND terminal_owner={original.Owner} AND terminal_id={original.Id}
            """).ToArrayAsync(ct);
        var spans = await db.Database.SqlQuery<Span>($"""
            SELECT line_key AS "Line",ordinal::int AS "Ordinal",root_id AS "Root",
                range_from AS "Start",range_to AS "End",account_digest AS "Account"
            FROM cp6_stock_posting_v1.root_legs WHERE tenant_id={db.CurrentTenantId}
              AND terminal_owner={original.Owner} AND terminal_id={original.Id}
            """).ToArrayAsync(ct);
        if (!Matches(effects, result, legs, spans)) return null;
        await StockPostingDisclosureV1.Require(db, reader, response, ct, capacity);
        var selected = spans.Where(s => s.Ordinal == 0 && s.Root == task.StockRoot)
            .Select(s => new ReturnStockSpanV1(s.Root, RmaRangeSetV1.Text(s.Start), RmaRangeSetV1.Text(s.End))).ToArray();
        if (selected.Length == 0) return null;
        var physical = StockIqcUseV1.Local(selected);
        if (notice.Scale.WholeUnits(task))
        {
            // 已应用的合格切片可能只含一箱的在库部分。实际出腿必须全部落在这些切片内。
            var accepted = application.AcceptedOnHand();
            if (accepted.Length == 0 || !QualityEffectCoordinatesV1.Covers(accepted, physical)) return null;
        }
        var local = notice.Scale.InspectionForUse(task, physical);
        var map = task.Context.Mapping;
        if (map.LocalUnit != map.CanonicalUnit) return null;
        return new(effect, result.SemanticDigest, map.LocalUnit, local,
            QualityEffectCoordinatesV1.Image(map, local, n => n, false),
            [new(StockIqcStoreV1.Consumer, original.Id, "1", original.Digest)]);
    }

    private static bool Matches(StockPostingLineEffectV1[] effects, ReturnStockResultV1 result, Leg[] legs, Span[] spans)
    {
        var ids = result.RelatedMovementIds;
        if (legs.Length != 2 * effects.Length || ids.Length != legs.Length || ids.Distinct().Count() != ids.Length ||
            legs.Any(l => l.Movement == null) || !ids.Order().SequenceEqual(legs.Select(l => l.Movement!.Value).Order()) ||
            spans.Length != 2 * effects.Sum(e => e.Spans.Length)) return false;
        var byLine = legs.ToDictionary(l => (l.Line, l.Ordinal));
        var exact = spans.ToHashSet();
        var totals = new List<ReturnStockRootV1>();
        foreach (var e in effects)
        {
            var rooted = e.Spans;
            foreach (var group in rooted.GroupBy(s => s.RootId))
                totals.Add(new(e.LineKey, group.Key, RmaRangeSetV1.Text(group.Sum(s =>
                    StockRmaPostingV1.Number(s.To) - StockRmaPostingV1.Number(s.From)))));
            for (var ordinal = 0; ordinal < 2; ++ordinal)
            {
                var leg = ordinal == 0 ? e.From : e.To;
                if (!byLine.Remove((e.LineKey, ordinal), out var saved) || saved.Kind != leg.Kind ||
                    saved.Delta != leg.Delta || saved.Unit != Digest(e.Unit) ||
                    !saved.Body.AsSpan().SequenceEqual(Encode(new { e.Leaf, e.Unit, Leg = leg, Spans = rooted }))) return false;
                var account = StockPostingLegsV1.Account(leg);
                foreach (var s in rooted)
                    if (!exact.Remove(new(e.LineKey, ordinal, s.RootId, StockRmaPostingV1.Number(s.From),
                        StockRmaPostingV1.Number(s.To), account))) return false;
            }
        }
        return byLine.Count == 0 && exact.Count == 0 && totals.SequenceEqual(result.Roots);
    }
}
