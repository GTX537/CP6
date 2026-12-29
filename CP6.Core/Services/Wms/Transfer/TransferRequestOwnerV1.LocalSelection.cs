using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Transfer.TransferEnvironmentStoreV1;
using Store = CP6.Core.Services.Wms.Transfer.TransferRequestStoreV1;
using Formal = CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Core.Services.Wms.Transfer;

public sealed partial class TransferRequestOwnerV1
{
    private sealed record LocalPlan(TransferMoveEvidenceV1 Evidence, StockPostingAuthorityV1 Plan,
        StockPostingSourceCutV1 Address, StockPostingLineEffectV1[] Effects, StockCapacityGroupV1 Capacity,
        string CapacityDigest, RsvUseGroup? Group, string OrderDigest, string Digest, byte[] Original);

    private async Task<LocalPlan> LocalSelection(OperationsAccessV1 root, OperationsAccessV1 a,
        TransferManagedViewV1 v, TransferManagedStageV1 stage, CancellationToken ct)
    {
        var signed = await ReadOrder(a, stage.Id, ct);
        var order = signed.Order;
        var approval = MoveApproval(v, stage);
        if (order.Deployment != v.Deployment || order.Tenant != db.CurrentTenantId) throw HiddenManaged();
        if (v.Deployment is not { Mode: "PRODUCTION", SandboxScopeId: null } ||
            order.RequestId != v.Id || order.Version != v.Version ||
            order.StageId != stage.Id || order.ContentDigest != v.ContentDigest || order.ApprovalId != v.Approval!.Id ||
            signed.Approval != approval || order.Performer == Guid.Empty || string.IsNullOrWhiteSpace(order.Device) ||
            string.IsNullOrWhiteSpace(order.Scan) || order.Intent.Id == Guid.Empty || !ManagedDigest(order.Intent.Digest) ||
            string.IsNullOrWhiteSpace(order.Intent.Version) || stage.Lines.Length is 0 or > ManagedLineLimit ||
            !order.Segments.Order().SequenceEqual(stage.Lines.Select(p => p.SegmentId).Order()) ||
            signed.Source.Producer != approval.Owner || signed.Uses.Any(u => u == null))
            throw Error("TRANSFER_INSTRUCTION_MISMATCH", 409);
        var reader = await root.SourceAsync(OperationsOwnerV1.Stock, ct);
        await ReadMovePools(reader, v.Deployment, stage.Lines, ct);
        var source = signed.Source;
        var plan = await source.ReadPlanAsync(db, reader, order.Intent, ct) ?? throw HiddenManaged();
        var registration = await source.RegistrationAsync(db, reader, order.Intent, ct);
        var key = new StockSourceCanonicalV1(approval.Owner, approval.Id);
        if (plan.Scope.Tenant != db.CurrentTenantId || plan.Scope.Actor != root.ActorId ||
            plan.Scope.Environment != v.Deployment.EnvironmentId || plan.Scope.Mode != "REAL" || plan.Scope.Sandbox != null)
            throw HiddenManaged();
        if (plan.Canonical != key || plan.Authority != approval || plan.Alias != null || plan.Manifest.PostingKind != "MOVE" ||
            plan.Request.Use.Action != "MOVE" || plan.Lines.Length != stage.Lines.Length ||
            registration is not { Kind: "MOVE", Operation: "MOVE", Transit: null } || registration.Canonical != key ||
            registration.Transport != key || registration.Intent != order.Intent || registration.Approval != approval ||
            registration.Scope != plan.Manifest.Scope || source.Purchase.StockEnvironment != plan.Scope.Environment ||
            plan.Intent.Digest != Formal.Digest(plan.Request)) throw Error("TRANSFER_INSTRUCTION_MISMATCH", 409);
        var address = StockPostingProviderV1.Validate(db, reader, source, order.Intent, plan);
        var effects = StockPostingLegsV1.Plan(plan.Manifest, plan.Request, plan.Conversions);
        var approvedLines = await MatchSelection(reader, v, stage, plan, effects, ct);
        var claims = plan.Lines.SelectMany(l => l.Claims).ToArray();
        if (!claims.Select(c => c.ClaimId).ToHashSet().SetEquals(signed.Uses.Select(u => u.ClaimId)))
            throw Error("USE_GROUP_INCOMPLETE", 409);
        var selection = new RsvUseStage("MOVE", effects, signed.Uses);
        var group = signed.Uses.Length == 0 ? null : ReservationUseGateV1.Freeze(selection);
        if (signed.Uses.Any(u => u.SourceDecisionRef != approval || u.ExecutionIdentity != approval ||
            !ReservationUseGateV1.Matches(u, claims.Where(c => c.ClaimId == u.ClaimId))))
            throw Error("USE_IDENTITY_CONFLICT", 409);
        var capacity = await StockCapacityGroupV1.Collect(db, reader, source, plan, ct)
            ?? throw Error("STOCK_CAPACITY_SOURCE_REQUIRED", 422);
        var capacityDigest = CapacityOccupancyStoreV1.GroupDigest(capacity.Proof);
        var orderDigest = OrderDigest(signed);
        var planDigest = StockMoveBatchV1.PlanDigest(plan);
        var digest = Store.Digest(new { orderDigest, registration, plan = planDigest,
            capacityDigest, group = group?.Digest, address.BusinessDigest });
        root.AtCommit(async t =>
        {
            // 来源只复读同一计划和登记，不重新获取采购前缀。业务摘要相同也不能替换批准或转换依据。
            var final = await source.ReadPlanAsync(db, reader, order.Intent, t) ?? throw HiddenManaged();
            if (final.Scope != plan.Scope || StockMoveBatchV1.PlanDigest(final) != planDigest ||
                await source.RegistrationAsync(db, reader, order.Intent, t) != registration)
                throw Error("TRANSFER_INSTRUCTION_CONFLICT", 409);
            // 执行后实物已换位置，只复核已配对的行和不可变身份，不再要求原库位仍有货。
            foreach (var fact in final.Lines)
                CheckPlanIdentity(v, approvedLines[fact.LineKey], fact);
        });
        var original = Formal.Encode(new { order, approval, stage.Lines, registration, plan.Manifest, plan.Request,
            facts = plan.Lines, conversions = plan.Conversions.Select(p => new { p.Key, p.Value }),
            capacity.Proof, group, digest });
        return new(signed, plan, address, effects, capacity, capacityDigest, group, orderDigest, digest, original);
    }

    private static void CheckPlanIdentity(TransferManagedViewV1 v, int index, StockPostingLineAuthorityV1 fact)
    {
        var line = v.Lines[index];
        RequireStockIdentity(line.Request.Product, line.Identity, fact.Dimensions, index + 1);
        if (!RsvRules.Code(fact.Use.PurposeRef) ||
            !SameIdentity(fact.Use.PurposeRef.Id, fact.Dimensions.OriginPurposeRef.Id))
            throw PurposeMismatch(index + 1);
    }

    private async Task<Dictionary<string, int>> MatchSelection(OperationsAccessV1 reader, TransferManagedViewV1 v, TransferManagedStageV1 stage,
        StockPostingAuthorityV1 plan, StockPostingLineEffectV1[] effects, CancellationToken ct)
    {
        var rows = stage.Lines.Select(p => p.Selection.StockId).Distinct().ToArray();
        var current = await reader.InventoryStocks().Where(x => rows.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var pieces = stage.Lines.ToDictionary(p => (p.RootId, N(p.RootFrom), N(p.RootTo)));
        if (effects.Select(e => e.Unit).Distinct().Count() != 1) throw Error("TRANSFER_MIXED_UNIT", 422);
        var approvedLines = new Dictionary<string, int>(StringComparer.Ordinal);
        ReturnStockOwnerV1? groupOwner = null, groupCatalogue = null;
        foreach (var e in effects)
        {
            if (e.Spans is not [var span] || !pieces.Remove((span.RootId, N(span.From), N(span.To)), out var piece))
                throw Error("TRANSFER_SELECTION_MISMATCH", 409);
            var index = Array.FindIndex(v.Lines, l => l.Request.Id == piece.Selection.RequestLineId);
            if (index < 0) throw Error("TRANSFER_SELECTION_MISMATCH", 409);
            var line = v.Lines[index];
            var from = line.Route.Origin;
            var to = line.Route.Destination;
            var fact = plan.Lines.Single(l => l.LineKey == e.LineKey);
            if (!current.TryGetValue(line.Route.StockId, out var stockRow)) throw HiddenManaged();
            CheckPlanIdentity(v, index, fact);
            var catalogue = CatalogueOwner(line.Request.Product.Owner);
            if (!SameOwner(groupOwner ??= fact.Dimensions.Owner, fact.Dimensions.Owner) ||
                !SameOwner(groupCatalogue ??= catalogue, catalogue) ||
                fact.Dimensions.Owner.Kind != stockRow.OwnerType || fact.OwnerCode != stockRow.OwnerCd)
                throw OwnerMismatch(index + 1);
            approvedLines.Add(e.LineKey, index);
            if (piece.Selection.StockId != stockRow.Id || e.From.Kind != "LOCATION" || e.To.Kind != "LOCATION" ||
                e.From.Location != from.LocationId || e.From.Warehouse != from.WarehouseId ||
                e.To.Location != to.LocationId || e.To.Warehouse != to.WarehouseId ||
                e.From.Delta != -N(piece.Selection.Quantity) || e.To.Delta != -e.From.Delta ||
                fact.Places.Single(p => p.Location == from.LocationId).Site != from.SiteId ||
                fact.Places.Single(p => p.Location == to.LocationId).Site != to.SiteId ||
                fact.LotCode != from.Lot || fact.ProductCode != stockRow.ProductCd || fact.Unit.Id != stockRow.UnitCd ||
                fact.Unit.Version != from.Unit.Version)
                throw Error("TRANSFER_SELECTION_MISMATCH", 409);
            await RequirePosition(line, span, ct);
        }
        if (pieces.Count != 0) throw Error("TRANSFER_SELECTION_MISMATCH", 409);
        return approvedLines;
    }

    private ReservationSessionV1 TransferUses(OperationsAccessV1 root, LocalPlan selected, Guid operation,
        CancellationToken ct)
    {
        if (selected.Evidence.Source is not IReservationUseParticipantV1 { ReservationAuthority: ReservationAuthorityV1 authority })
            throw Error("USE_REGISTRATION_REQUIRED", 409);
        return new(db, root, stock, authority, new(operation, "useProtect", Guid.Empty, System.Text.Json.JsonSerializer.SerializeToElement(new { })), ct);
    }

    private async Task<TransferManagedMoveV1> PrepareLocal(OperationsAccessV1 root, LocalPlan selected,
        TransferManagedMoveV1 instruction, CancellationToken ct)
    {
        var plan = selected.Plan;
        var uses = Array.Empty<Guid>();
        if (selected.Group is { } group)
            uses = await TransferUses(root, selected, instruction.PrepareOperationId, ct)
                .PrepareTransfer(group, plan.Manifest.Scope, plan.Scope.Environment);
        else
            await ReservationUseGateV1.RequireOccupancy(db, new("MOVE", selected.Effects, []), ct);
        await selected.Capacity.PrepareLocalMove(selected.Effects, ct);
        return instruction with { Uses = uses, GroupDigest = selected.Group?.Digest };
    }

    private async Task<TransferManagedMoveV1> ExecuteLocal(OperationsAccessV1 root, LocalPlan selected,
        TransferManagedMoveV1 instruction, TransferManagedViewV1 v, TransferManagedStageV1 stage,
        TransferDemandBudgetV1 budget, CancellationToken ct)
    {
        var operation = instruction.ExecuteOperationId;
        var request = selected.Plan;
        var response = await stock.PostSourceWithinOwnerAsync(root, selected.Evidence.Source, instruction.Intent, operation, ct,
            preparedMove: instruction);
        if (response is not { Status: "SUCCEEDED", CommitKnowledge: "COMMITTED", Result: { } result, Simulation: false } ||
            result.Receipt != new ReturnStockReceiptRefV1("WMS-STOCK-01", response.OperationId.ToString("D"), "1") ||
            response.Locator != new ReturnStockLocatorV1("TRANSFER", stage.Id.ToString("D"), operation) ||
            result.SemanticDigest != selected.Address.BusinessDigest || result.Roots.Length != selected.Effects.Length ||
            result.RelatedMovementIds.Length != 2 * result.Roots.Length ||
            result.RelatedMovementIds.Distinct().Count() != result.RelatedMovementIds.Length ||
            selected.Effects.Any(e => result.Roots.Count(r => r.LineKey == e.LineKey &&
                r.RootId == e.Spans.Single().RootId && N(r.Quantity) == e.To.Delta) != 1))
            throw Error("TRANSFER_STOCK_RESULT_MISMATCH", 409);
        var digest = Formal.Digest(response);
        var amount = Q(result.Roots.Sum(r => N(r.Quantity)));
        // 不能把先前另一笔库存提交追认为本次执行。保存点回退或原件丢失也必须中止整个外层。
        async Task Check(CancellationToken t)
        {
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.executions e
                  JOIN cp6_stock_posting_v1.results r ON (r.tenant_id,r.owner,r.terminal_id)=
                    (e.tenant_id,e.terminal_owner,e.terminal_id)
                  WHERE e.tenant_id={db.CurrentTenantId} AND e.terminal_id={response.OperationId}
                    AND e.terminal_owner='WMS-STOCK-01' AND e.producer='TRANSFER'
                    AND e.execution_key={stage.Id.ToString("D")} AND e.writer_xid=pg_current_xact_id_if_assigned()
                    AND r.intent_id={instruction.Intent.Id} AND r.command_id={operation} AND r.body={Formal.Encode(response)}
                    AND r.actor_id={root.ActorId}) AS "Value"
                """).SingleAsync(t)) throw Error("TRANSFER_STOCK_RESULT_MISMATCH", 409);
        }
        await Check(ct);
        root.AtCommit(Check);
        if (instruction.GroupDigest is { } group)
            await TransferUses(root, selected, operation, ct).CompleteTransfer(request.Canonical, group, instruction.Uses,
                new("TRANSFER", stage.Id.ToString("D"), v.Version, Store.Digest(new { v.Id, stage.Lines, operation, digest })),
                result.Receipt);
        foreach (var line in v.Lines.Select(l => l.Request).Where(l => stage.Lines.Any(p => p.Selection.RequestLineId == l.Id)))
            await budget.Complete(line.BudgetKey, line.BindingId, v.Id, line.Id, ct);
        return instruction with { Posting = "POSTED", Receipt = result.Receipt, Quantity = amount,
            Movements = result.RelatedMovementIds, ReceiptDigest = digest };
    }
}
