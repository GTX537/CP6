using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.QualityEffectCoordinatesV1;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed class StockIqcUseV1(CP6Context db, ScopeAuthorizationFenceV1 scope, IqcInspectionOwnerV1 iqc,
    IStockNonQualityRestrictionsV1? restrictions)
{
    private static OrderPriceCorrectionException Blocked() => new("STOCK_QUALITY_NOT_RELEASED", 422);

    internal sealed record Held(StockIqcUseV1 Participant, Guid Root, IqcInspectionOwnerV1.StockGuard Guard)
    {
        internal Task Record(OperationsAccessV1 reader, CancellationToken ct) => Participant.Record(reader, Guard, ct);
    }

    private Task Record(OperationsAccessV1 reader, IqcInspectionOwnerV1.StockGuard guard, CancellationToken ct) =>
        iqc.RecordEffectUseAsync(db, reader, guard, ct);

    internal StockIqcRestrictionsV1? ReservationSource(CP6Context context, Guid environment) =>
        ReferenceEquals(context, db) && scope.Owns(db) && iqc.StockEnvironment == environment &&
        scope.EnvironmentId == environment && restrictions != null ? new(iqc, restrictions) : null;

    internal Task<IqcInspectionOwnerV1.ReservationBatch> HoldReservation(OperationsAccessV1 reader, Guid[] roots,
        ReturnStockUseV1 use, StockPostingSourceCutV1? address, Guid? command, ReturnStockSpanV1[] spans, CancellationToken ct,
        Action<DateTimeOffset>? checkUseWindow = null) =>
        iqc.HoldReservationAsync(db, reader, roots, use, address, command, spans, ct, checkUseWindow);

    internal async Task<Held?> ForControl(OperationsAccessV1 reader, StockControlAdmissionV1 plan, StockActionInputV1 request,
        StockPostingSourceCutV1 address, Guid command, CancellationToken ct, IqcInspectionOwnerV1.ReservationBatch? reservation = null)
    {
        var field = request.WriteKind switch
        {
            "CLAIM_CREATE" => "backing", "CLAIM_REBIND" => "newSpans",
            "CLAIM_ALLOCATE" or "CLAIM_PICK" or "CLAIM_BACKING" => "spans", _ => null
        };
        if (field == null) return null;
        var spans = request.Input.GetProperty(field).Deserialize<ReturnStockSpanV1[]>(RmaFormalStoreV1.Json) ?? throw Blocked();
        if (!await Requires(spans, ct)) return null;
        var action = request.WriteKind switch { "CLAIM_ALLOCATE" => "ALLOCATE", "CLAIM_PICK" => "PICK", _ => "RESERVE" };
        var input = request.Input;
        if (request.WriteKind != "CLAIM_CREATE")
        {
            var bytes = await db.Database.SqlQuery<byte[]>($"""
                SELECT a.original_intent AS "Value" FROM cp6_stock_posting_v1.action_results a
                JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
                WHERE a.tenant_id={db.CurrentTenantId} AND a.subject_id={plan.Subject} AND a.revision=1
                  AND e.write_kind='CLAIM_CREATE' AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                """).SingleOrDefaultAsync(ct) ?? throw Blocked();
            input = JsonSerializer.Deserialize<JsonElement>(bytes).GetProperty("request").GetProperty("input");
            if (request.WriteKind == "CLAIM_PICK" && reservation != null &&
                (input.GetProperty("sourceGrantRef").Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json) != plan.Grant ||
                 input.GetProperty("baseUomRef").Deserialize<ReturnStockCodeV1>(RmaFormalStoreV1.Json) != plan.Unit))
                throw RmaFormalStoreV1.Error("SOURCE_BINDING_MISMATCH", 409);
        }
        var use = input.GetProperty("requestedUse").Deserialize<ReturnStockUseV1>(RmaFormalStoreV1.Json) ?? throw Blocked();
        if (use.Action != "RESERVE" || plan.Environment != scope.EnvironmentId || plan.Mode != "REAL") throw Blocked();
        if (plan.ReservationPool != null || reservation != null && request.WriteKind == "CLAIM_PICK")
        {
            if (reservation == null || restrictions == null || plan.OriginalCommand != command ||
                request.WriteKind is not ("CLAIM_CREATE" or "CLAIM_BACKING" or "CLAIM_ALLOCATE" or "CLAIM_PICK")) throw Blocked();
            reservation.RequireEffect(spans);
            var guard = await reservation.Begin(reader, address, command, use, ct);
            return new(this, spans[0].RootId, guard);
        }
        return await Begin(reader, address, spans, command, use with { Action = action }, ct);
    }

    internal async Task<Held?> ForPosting(OperationsAccessV1 reader, StockPostingAuthorityV1 plan,
        StockPostingSourceCutV1 address, Guid command, CancellationToken ct)
    {
        if (plan.Manifest.PostingKind is not ("CONSUME" or "SHIP")) return null;
        var spans = StockPostingLegsV1.Plan(plan.Manifest, plan.Request, plan.Conversions)
            .SelectMany(leg => leg.Spans).ToArray();
        if (!await Requires(spans, ct)) return null;
        if (plan.Scope.Mode != "REAL" || plan.Scope.Environment != scope.EnvironmentId || plan.Scope.Sandbox != null ||
            plan.Request.Use.Action != plan.Manifest.PostingKind || plan.Lines.Any(line => line.QualityState != "RELEASED"))
            throw Blocked();
        var held = await Begin(reader, address, spans, command, plan.Request.Use, ct);
        var decision = IqcQualityNoticeV1.Wire(held.Guard.Decision);
        if (plan.Lines.Any(line => !InboundReceiptContractV1.SameReference(decision, line.QualityDecision))) throw Blocked();
        return held;
    }

    private async Task<bool> Requires(ReturnStockSpanV1[] spans, CancellationToken ct)
    {
        var roots = spans.Select(span => span.RootId).Distinct().ToArray();
        return roots.Length != 0 && await StockQuantityControlV1.PendingPurchaseRoots(db, await StockCommittedCutV1.Capture(db, ct))
            .AnyAsync(root => roots.Contains(root), ct);
    }

    internal static QualityRangeV1[] Local(IEnumerable<ReturnStockSpanV1> spans) =>
        Normalize(spans.Select(span => new QualityRangeV1(Text(StockRmaPostingV1.Number(span.From)),
            Text(StockRmaPostingV1.Number(span.To)))).ToArray());

    internal static QualityEffectIdentityV1 Ordinary(IqcFrozenTaskV1 task, IqcDecisionV1 decision, Guid command,
        string action) => new(StockIqcStoreV1.Consumer, $"{decision.StockKey:D}/{command:D}", "ORDINARY_STOCK_USE",
            task.Source, task.Part.ToString("D"), action);

    private async Task<Held> Begin(OperationsAccessV1 reader, StockPostingSourceCutV1 address, ReturnStockSpanV1[] spans,
        Guid command, ReturnStockUseV1 use, CancellationToken ct)
    {
        if (!reader.OwnsContext(db) || restrictions == null || spans.Length == 0 || spans.Any(span => span.RootId != spans[0].RootId))
            throw Blocked();
        var root = spans[0].RootId;
        var lease = await scope.AcquireAsync(ct);
        var store = new StockIqcStoreV1(db, scope.EnvironmentId);
        var before = await StockCommittedCutV1.Capture(db, ct);
        var task = await store.ReceivedTask(root, before, ct) ?? throw Blocked();
        var history = await new IqcDispositionStoreV1(db, scope.EnvironmentId).Read(task, ct);
        if (history.Current?.Decision is not { } decision || await store.Received(decision.StockKey, ct) is not { } notice ||
            notice.Task.StockRoot != root || notice.Task.Id != task || notice.Decision.Reference != decision.Reference ||
            await store.Result(notice, before, ct) is not { Receipt.State: "APPLIED" or "APPLIED_WITH_NONCURRENT_SUBJECTS" })
            throw Blocked();
        var effect = Ordinary(notice.Task, decision, command, use.Action);
        var physical = Local(spans);
        var guard = await iqc.FinalCurrentGuardAsync(db, reader, lease, task, effect,
            notice.Scale.InspectionForUse(notice.Task, physical), address.BusinessDigest, ct, address);
        if (guard.Decision != decision.Reference) throw Blocked();
        var cut = await StockCommittedCutV1.Capture(db, ct);
        var pools = await store.Pools(root, cut, ct);
        if (pools.Length == 0) throw Blocked();
        var positions = await StockAvailabilityProjectionV1.Physical(db, pools[0], cut, ct);
        var held = positions.Where(position => position.Root == root).ToArray();
        var ranges = StockIqcStoreV1.Split(notice, held);
        var selected = ranges.Where(slice => slice.PoolId != null && physical.Any(segment =>
            StockRmaPostingV1.Number(segment.From) < StockRmaPostingV1.Number(slice.To) &&
            StockRmaPostingV1.Number(segment.To) > StockRmaPostingV1.Number(slice.From))).ToArray();
        if (selected.Length == 0 || selected.Any(slice => slice.Quality != "ACCEPTED") ||
            !Covers(Local(selected.Select(slice => new ReturnStockSpanV1(root, slice.From, slice.To))), physical)) throw Blocked();
        var targets = selected.Select(slice => slice.PoolId!.Value).Distinct().Order().ToArray();
        await StockQuantityControlV1.RequireReadablePools(reader, targets, ct);
        var requested = new StockRequestedUseV1(use.Action, use.PurposeRef, use.DemandRef, use.TechnicalRequirementRef);
        async Task<string> Check(CancellationToken token)
        {
            if (!await restrictions.CanUseAsync(db, reader, requested, targets, token)) throw Blocked();
            var proofs = new List<object>();
            foreach (var pool in targets)
            {
                var question = new StockAvailabilityQuestionV1(pool, use.Action, use.PurposeRef.Id, requested);
                var facts = await restrictions.ReadAsync(db, reader, question, cut, token);
                if (!StockIqcRestrictionsV1.Complete(facts, question, cut)) throw Blocked();
                foreach (var fact in facts.OrderBy(fact => fact.Kind))
                {
                    var head = fact.NativeHead!;
                    if (!await restrictions.CanDiscloseAsync(db, reader, head, token) ||
                        fact.Blocked.Any(span => span.RootId == root && Intersects(physical, Local([span])))) throw Blocked();
                    proofs.Add(new { pool, kind = fact.Kind.ToString(), head, fact.Blocked });
                }
            }
            return IqcEvidenceV1.Digest(proofs);
        }
        var basis = await Check(ct);
        reader.AtCommit(async token =>
        {
            if (basis != await Check(token)) throw Blocked();
        });
        return new(this, root, guard);
    }
}
