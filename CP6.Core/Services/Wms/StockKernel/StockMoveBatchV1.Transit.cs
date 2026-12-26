using System.Text.Json;
using CP6.Core.Services.Wms.Reservations;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.StockKernel.StockProfileRegistryV1;
using Metadata = CP6.Core.Services.Wms.StockMovementService.MoveStockMetadata;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed partial class StockMoveBatchV1
{
    private readonly Dictionary<string, Metadata> transitMetadata = new(StringComparer.Ordinal);
    private sealed record Sent(Guid Id, string Digest, string Scope, byte[] Body, byte[] Intent);

    internal void RememberDispatch(StockPostingLineEffectV1 effect, Metadata metadata) =>
        transitMetadata.Add(effect.LineKey, metadata);

    internal Metadata? ArrivalMetadata(StockPostingLineEffectV1 effect) => effect.From.Kind != "TRANSIT" ? null :
        transitMetadata.GetValueOrDefault(effect.LineKey) ?? throw Unproven();

    // 每个跨站根段均须有原需求的方向许可，所有相交的随行绑定再逐笔核对，不能用总量覆盖。
    internal static IEnumerable<StockMoveRouteV1> RequiredRoutes(StockMoveSegmentV1[] segments, StockMoveGrantV1[] grants)
    {
        foreach (var segment in segments.Where(s => s.FromSite != s.ToSite))
        {
            yield return new(segment, null);
            foreach (var grant in grants.Where(g => g.Line == segment.Line &&
                g.Selected.Any(s => RsvRules.Overlap(s, segment.Span))))
                yield return new(segment, grant);
        }
    }

    private static void RequireTransitPlan(StockMoveRegistrationV1 registration, StockPostingAuthorityV1 plan,
        StockPostingLineEffectV1[] effects)
    {
        if (registration.Kind == "MOVE")
        {
            if (registration.Transit != null) throw Unproven();
            return;
        }
        var receive = registration.Kind == "TRANSIT_RECEIVE";
        if (registration.Transit is not { } transit || transit.Length != effects.Length ||
            transit.Any(t => t == null || string.IsNullOrWhiteSpace(t.Line) || t.Origin == null || t.Destination == null ||
                !RsvRules.Ref(t.Account) || t.Origin.Location == t.Destination.Location ||
                new[] { t.Origin, t.Destination }.Any(p => p.Site == Guid.Empty || p.Warehouse == Guid.Empty ||
                    p.Location == Guid.Empty || !RsvRules.Ref(p.Original))) ||
            transit.DistinctBy(t => t.Line).Count() != transit.Length) throw Unproven();
        foreach (var effect in effects)
        {
            var item = transit.SingleOrDefault(t => t.Line == effect.LineKey) ?? throw Unproven();
            var location = plan.Lines.Single(l => l.LineKey == item.Line).Places.Single();
            if (location != (receive ? item.Destination : item.Origin) || item.Account != (receive ? effect.From : effect.To).Basis ||
                (receive ? item.Dispatch is not { Owner: "WMS-STOCK-01" } || item.Dispatch.Id == Guid.Empty ||
                    string.IsNullOrWhiteSpace(item.DispatchLine) : item.Dispatch != null || item.DispatchLine != null))
                throw Unproven();
        }
    }

    // 具名实收还必须命中指定的已提交发出行，不能借同账户的另一笔原件。原空间内的净在途量由容量组复核。
    private async Task RequireDispatchAsync(StockCommittedCutV1 cut, bool initial, CancellationToken ct)
    {
        var receipt = key.Registration.Transit!;
        var ids = receipt.Select(r => r.Dispatch!.Id).Distinct().ToArray();
        var selected = effects.SelectMany(e => e.Spans.Select(span =>
            (Span: span, Origin: receipt.Single(r => r.Line == e.LineKey)))).ToArray();
        // 同账户可能再次发出同一段。净额恢复不等于旧发出重新可收。
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM unnest({selected.Select(s => s.Span.RootId).ToArray()},
                {selected.Select(s => RsvRules.Qty(s.Span.From)).ToArray()},
                {selected.Select(s => RsvRules.Qty(s.Span.To)).ToArray()},
                {selected.Select(s => s.Origin.Dispatch!.Id).ToArray()},
                {selected.Select(s => s.Origin.DispatchLine!).ToArray()}) q(root,lo,hi,dispatch,line)
            JOIN cp6_stock_posting_v1.root_legs l ON l.root_id=q.root AND l.ordinal=0
                AND l.range_from<q.hi AND l.range_to>q.lo
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            JOIN cp6_stock_posting_v1.results r ON (e.tenant_id,e.terminal_owner,e.terminal_id)=(r.tenant_id,r.owner,r.terminal_id)
            CROSS JOIN LATERAL jsonb_array_elements(NULLIF(convert_from(r.original_intent,'UTF8')::jsonb
                ->'moveAdmission'->'key'->'registration'->'transit','null'::jsonb)) item
            WHERE l.tenant_id={key.Tenant} AND l.terminal_owner='WMS-STOCK-01'
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{cut.For(db)}::pg_snapshot)
              AND item->>'line'=l.line_key AND (item->'dispatch'->>'id')::uuid=q.dispatch
              AND item->>'dispatchLine'=q.line) AS "Value"
            """).SingleAsync(ct)) throw Unproven();
        var sent = await db.Database.SqlQuery<Sent>($"""
            SELECT e.terminal_id AS "Id",e.result_digest AS "Digest",e.scope_digest AS "Scope",
                   r.body AS "Body",r.original_intent AS "Intent"
            FROM cp6_stock_posting_v1.executions e JOIN cp6_stock_posting_v1.results r
              ON (r.tenant_id,r.owner,r.terminal_id)=(e.tenant_id,e.terminal_owner,e.terminal_id)
            WHERE e.tenant_id={db.CurrentTenantId} AND e.terminal_owner='WMS-STOCK-01'
              AND e.terminal_id=ANY({ids}) AND e.write_kind='POSTING'
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{cut.For(db)}::pg_snapshot)
            """).ToArrayAsync(ct);
        if (sent.Length != ids.Length) throw StockMoveAdmissionV1.Hidden();
        var reader = access.ForStockRead(db);
        foreach (var row in sent)
        {
            var original = new StockPostingOriginalV1("WMS-STOCK-01", row.Id, row.Digest);
            if (!await owner.CanReadOriginalAsync(db, reader, original, ct)) throw StockMoveAdmissionV1.Hidden();
            using var doc = JsonDocument.Parse(row.Intent);
            var saved = doc.RootElement;
            if (!saved.TryGetProperty("moveAdmission", out var approval) ||
                !saved.TryGetProperty("capacityGroup", out var capacity) ||
                !approval.TryGetProperty("transitMetadata", out var metadata)) throw Unproven();
            var reference = saved.GetProperty("intent").Deserialize<ReturnStockPlanRefV1>(RmaFormalStoreV1.Json)!;
            var prior = await owner.ReadPlanAsync(db, reader, reference, ct) ?? throw StockMoveAdmissionV1.Hidden();
            var address = StockPostingProviderV1.Validate(db, reader, owner, reference, prior);
            var result = JsonSerializer.Deserialize<ReturnStockResponseV1>(row.Body, RmaFormalStoreV1.Json)!;
            var proof = capacity.Deserialize<StockCapacityProofV1>(RmaFormalStoreV1.Json) ?? throw Unproven();
            var was = approval.GetProperty("key").Deserialize<StockMoveKeyV1>(RmaFormalStoreV1.Json) ?? throw Unproven();
            var priorGrants = approval.GetProperty("grants").Deserialize<StockMoveGrantV1[]>(RmaFormalStoreV1.Json) ?? throw Unproven();
            if (row.Digest != Digest(result) || result.OperationId != row.Id || result.Status != "SUCCEEDED" ||
                result.Simulation || was.Tenant != key.Tenant || was.Environment != key.Environment ||
                was.Mode != "REAL" || was.Sandbox != null || was.Registration.Kind != "TRANSIT_DISPATCH" ||
                was.Registration.Transit == null || address.ScopeDigest != row.Scope ||
                address.Canonical != was.Registration.Canonical || address.Transport != was.Registration.Transport ||
                prior.Scope.Environment != key.Environment || prior.Scope.Mode != key.Mode || prior.Scope.Sandbox != null ||
                prior.Manifest.PostingKind != "TRANSIT_DISPATCH" ||
                Key(prior, was.Registration, proof, priorGrants).PlanDigest != was.PlanDigest ||
                was.CapacityDigest != CapacityOccupancyStoreV1.GroupDigest(proof) || was.GrantsDigest != Digest(priorGrants))
                throw Unproven();
            await StockPostingDisclosureV1.Require(db, reader, result, ct, proof);
            var sentEffects = StockPostingLegsV1.Plan(prior.Manifest, prior.Request, prior.Conversions);
            foreach (var item in receipt.Where(r => r.Dispatch!.Id == row.Id))
            {
                var full = was.Registration.Transit.SingleOrDefault(s => s.Line == item.DispatchLine) ?? throw Unproven();
                var sentLine = prior.Lines.Single(l => l.LineKey == full.Line);
                var sentEffect = sentEffects.Single(e => e.LineKey == full.Line);
                var now = plan.Lines.Single(l => l.LineKey == item.Line);
                var received = effects.Single(e => e.LineKey == item.Line);
                if (item.Dispatch != original || full.Account != item.Account || full.Origin != item.Origin ||
                    full.Destination != item.Destination || sentEffect.To.Basis != item.Account ||
                    now.Dimensions != sentLine.Dimensions || now.Use != sentLine.Use || now.Unit != sentLine.Unit ||
                    now.ProductCode != sentLine.ProductCode || now.OwnerCode != sentLine.OwnerCode || now.LotCode != sentLine.LotCode ||
                    was.Registration.ProductionMode != key.Registration.ProductionMode ||
                    received.Spans.Any(s => !sentEffect.Spans.Any(p => Covers(p, s))) ||
                    !metadata.TryGetProperty(full.Line, out var data)) throw Unproven();
                foreach (var claim in now.Claims)
                foreach (var span in claim.Spans)
                    if (!sentLine.Claims.Any(c => c.ClaimId == claim.ClaimId && c.BindingId == claim.BindingId &&
                        c.Spans.Any(s => Covers(s, span)))) throw Unproven();
                foreach (var grant in grants.Where(g => g.Line == item.Line))
                    if (!priorGrants.Any(g => g.Line == full.Line && g.Claim == grant.Claim && g.Binding == grant.Binding &&
                        g.Demand == grant.Demand && g.Grant.Reference == grant.Grant.Reference && g.Request == grant.Request))
                        throw Unproven();
                var carried = data.Deserialize<Metadata>(RmaFormalStoreV1.Json) ?? throw Unproven();
                if (carried.RecallFlag || carried.OwnerType != now.Dimensions.Owner.Kind || carried.OwnerCd != now.OwnerCode ||
                    carried.UnitCd != now.Unit.Id || carried.QcStatus != CP6.Entity.DomainModels.Wms.StockQcStatus.Passed)
                    throw Unproven();
                if (initial) transitMetadata.Add(item.Line, carried);
                else if (transitMetadata.GetValueOrDefault(item.Line) != carried) throw Unproven();
            }
        }
        await reader.ValidateFinalAsync(ct);
    }

    private static bool Covers(ReturnStockSpanV1 sent, ReturnStockSpanV1 selected) =>
        sent.RootId == selected.RootId && RsvRules.Qty(sent.From) <= RsvRules.Qty(selected.From) &&
        RsvRules.Qty(sent.To) >= RsvRules.Qty(selected.To);
}
