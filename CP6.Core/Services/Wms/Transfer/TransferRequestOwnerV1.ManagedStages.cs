using CP6.Core.Services.Integration;
using static CP6.Core.Services.Wms.Transfer.TransferEnvironmentStoreV1;
using Store = CP6.Core.Services.Wms.Transfer.TransferRequestStoreV1;

namespace CP6.Core.Services.Wms.Transfer;

public sealed partial class TransferRequestOwnerV1
{
    private static TransferManagedViewV1 SealManaged(TransferManagedViewV1 v)
    {
        decimal Sum(string state) => v.Stages.Where(s => s.State == state).SelectMany(s => s.Lines).Sum(p => N(p.Selection.Quantity));
        var tag = Store.Digest(new { v.Id, v.Deployment, v.Revision, v.State, v.ContentDigest, v.Approval, v.Stages });
        var completed = v.Stages.Where(s => s.State == "COMPLETED").Sum(s => N(s.Move!.Quantity!));
        return v with { Etag = $"\"{tag}\"", Allocated = Q(Sum("ALLOCATED") + Sum("ISSUED")),
            Completed = Q(completed), Unknown = Q(Sum("UNKNOWN") + Sum("PREPARED")) };
    }

    private async Task<TransferManagedStageV1> AllocateManaged(OperationsAccessV1 a, TransferManagedStoreV1 store,
        TransferManagedViewV1 v, TransferStageSelectionV1[] selections, CancellationToken ct)
    {
        var byId = v.Lines.ToDictionary(l => l.Request.Id);
        var occupied = v.Stages.Where(TransferManagedStoreV1.Counts).SelectMany(s => s.Lines).ToList();
        var pending = v.Stages.Where(s => TransferManagedStoreV1.Counts(s) && s.State != "COMPLETED")
            .SelectMany(s => s.Lines).ToList();
        var other = await store.Occupied(v.Id, v.Lines.Select(l => l.Route.Origin.RootId).Distinct().ToArray(), ct);
        var pieces = new List<TransferManagedPieceV1>();
        foreach (var selection in selections)
        {
            if (!byId.TryGetValue(selection.RequestLineId, out var line) || selection.StockId != line.Route.StockId
                || selection.RequestFrom == null || !Quantity.IsMatch(selection.RequestFrom))
                throw Error("TRANSFER_STAGE_INPUT_INVALID", 400);
            var from = N(selection.RequestFrom);
            var to = from + N(Amount(selection.Quantity));
            var root = line.Route.Origin.RootId;
            var rootFrom = N(line.Route.RootFrom) + from;
            var rootTo = N(line.Route.RootFrom) + to;
            var demand = N(line.Route.DemandFrom);
            if (to > N(line.Request.BaseQuantity) || occupied.Any(p => p.Selection.RequestLineId == selection.RequestLineId
                && N(p.Selection.RequestFrom) < to && from < N(p.RequestTo))
                || pending.Concat(other).Any(p => p.RootId == root && N(p.RootFrom) < rootTo && rootFrom < N(p.RootTo)))
                throw Error("TRANSFER_REQUEST_RANGE_UNAVAILABLE", 409);
            var piece = new TransferManagedPieceV1(Guid.NewGuid(), selection, Q(to), Q(demand + from),
                Q(demand + to), root, Q(rootFrom), Q(rootTo));
            pieces.Add(piece);
            occupied.Add(piece);
            pending.Add(piece);
        }
        // 需求段终身保留，库存根按当前实物落点复核。先检查整组历史读权，再判断具体位置。
        var known = await store.StockRoots(pieces.Select(p => p.RootId).Distinct().ToArray(), ct);
        if (known.Length != 0)
        {
            var actual = pieces.Where(p => known.Contains(p.RootId)).ToArray();
            await ReadMovePools(await a.SourceAsync(OperationsOwnerV1.Stock, ct), v.Deployment, actual, ct);
            foreach (var piece in actual)
                await RequirePosition(byId[piece.Selection.RequestLineId], new(piece.RootId, piece.RootFrom, piece.RootTo), ct);
        }
        return new(Guid.NewGuid(), a.ActorId, "ALLOCATED", [.. pieces]);
    }

    private async Task RequireManagedApproval(OperationsAccessV1 a, TransferManagedViewV1 v, CancellationToken ct)
    {
        if (v.Approval is not { Decision: "APPROVED" } approved || approved.ContentDigest != v.ContentDigest
            || approved.RequestVersion != v.Version || approved.ActorId == v.CreatorId || approved.ActorId == v.AuthorId
            || approved.ActorId == v.SubmitterId)
            throw Error("TRANSFER_APPROVAL_REQUIRED", 409);
        async Task Check(CancellationToken t)
        {
            await owner.TransferApprovalAuthorityAsync(approved.ActorId, t);
            var access = await owner.ManagedTransferApproverReadAsync(approved.ActorId, t);
            await access.RequireManagedTransferScope(t);
            await CheckManagedVisibility(access, v, t);
        }
        await Check(ct);
        a.AtCommit(Check);
    }

    private async Task<TransferManagedViewV1> ChangeManaged(OperationsAccessV1 a, TransferEnvironmentRegistrationV1 registration,
        TransferManagedStoreV1 store, Guid id, string action, TransferManagedDecisionV1 c, CancellationToken ct)
    {
        var v = await store.Current(id, ct);
        await ManagedVisible(a, v, ct);
        if (c.StageId is { } stageId && !v.Stages.Any(s => s.Id == stageId)) throw HiddenManaged();
        await RequireUnreserved(a, store, c.OperationId, ct);
        ExpectedManaged(v, c.ExpectedRevision, c.Etag, c.ContentDigest);
        var valid = action switch
        {
            "SUBMIT" => v.State == "DRAFT",
            "APPROVE" or "REJECT" => v.State == "SUBMITTED",
            "WITHDRAW" => v.State is "DRAFT" or "SUBMITTED" && v.Stages.Length == 0 && v.Approval == null,
            "STOP" => v.State is "DRAFT" or "SUBMITTED" or "APPROVED",
            "NO_EFFECT" => v.State is "APPROVED" or "STOPPING",
            _ => v.State == "APPROVED"
        };
        if (!valid) throw Error("TRANSFER_STATE_CONFLICT", 409);
        if (action is "APPROVE" or "REJECT" && (v.CreatorId == a.ActorId || v.AuthorId == a.ActorId || v.SubmitterId == a.ActorId))
            throw Error("TRANSFER_INDEPENDENT_APPROVER_REQUIRED", 403);

        // 撤回、停止和未发生确认只收窄已有份额，不因签发依据过期而阻断收尾。
        if (action is "SUBMIT" or "APPROVE" or "ALLOCATE")
        {
            if (action == "ALLOCATE") await RequireManagedApproval(a, v, ct);
            var current = await ResolveManaged(a, registration,
                v.Lines.Select(l => new TransferManagedLineInputV1(l.Request.Input, l.Route)).ToArray(),
                id, v.Lines.Select(l => l.Request).ToArray(), ct);
            RequireCurrentLines(v, current);
        }
        var budget = await Budget(v.Deployment, v.Lines.Select(l => l.Request.BudgetKey), ct);
        foreach (var line in v.Lines.Select(l => l.Request))
            await budget.RequireBinding(v.Id, line, ct);

        switch (action)
        {
            case "WITHDRAW":
                v = v with { State = "CLOSED" };
                break;
            case "SUBMIT":
                v = v with { State = "SUBMITTED", SubmitterId = a.ActorId };
                break;
            case "APPROVE":
            case "REJECT":
                var state = action == "APPROVE" ? "APPROVED" : "REJECTED";
                v = v with { State = state, Approval = new(Guid.NewGuid(), a.ActorId, v.Version, v.ContentDigest,
                    DateTimeOffset.UtcNow, state) };
                break;
            case "ALLOCATE":
                var stage = await AllocateManaged(a, store, v, c.Lines, ct);
                v = v with { Stages = [.. v.Stages, stage] };
                break;
            case "STOP":
                if (v.Stages.Any(s => s.State == "PREPARED")) throw Error("TRANSFER_STAGE_UNKNOWN", 409);
                v = v with { State = "STOPPING", Stages = v.Stages.Select(s =>
                    s.State is "ALLOCATED" or "ISSUED" ? s with { State = "STOPPED" } : s).ToArray() };
                break;
            default:
                var prior = v.Stages.Single(s => s.Id == c.StageId);
                var replacement = action switch
                {
                    "MARK_UNKNOWN" when prior.State == "ALLOCATED" => prior with { State = "UNKNOWN", ReportedBy = a.ActorId },
                    "STOP_STAGE" when prior.State is "ALLOCATED" or "ISSUED" => prior with { State = "STOPPED" },
                    "STOP_STAGE" when prior.State is "UNKNOWN" or "PREPARED" => throw Error("TRANSFER_STAGE_UNKNOWN", 409),
                    "NO_EFFECT" when prior.State == "UNKNOWN" && (a.ActorId == prior.AllocatedBy || a.ActorId == prior.ReportedBy)
                        => throw Error("TRANSFER_INDEPENDENT_CONFIRMATION_REQUIRED", 403),
                    "NO_EFFECT" when prior.State == "UNKNOWN" => prior with { State = "NO_EFFECT", ConfirmedBy = a.ActorId },
                    _ => throw Error("TRANSFER_STATE_CONFLICT", 409)
                };
                v = v with { Stages = v.Stages.Select(s => s.Id == prior.Id ? replacement : s).ToArray() };
                break;
        }
        if (v.State == "STOPPING" && !v.Stages.Any(s => s.State == "UNKNOWN")) v = v with { State = "CLOSED" };
        if (v.State is "CLOSED" or "REJECTED")
            v = await CloseManagedBudget(v, budget, ct);
        return SealManaged(v with { Revision = Next(v.Revision) });
    }

    private static void RequireCurrentLines(TransferManagedViewV1 v, ManagedSource[] current)
    {
        for (var i = 0; i < current.Length; i++)
        {
            var original = v.Lines[i];
            var l = current[i].Line;
            using var demand = System.Text.Json.JsonDocument.Parse(original.Request.DemandOriginalJson);
            var signed = demand.RootElement;
            if (signed.GetProperty("quantity").GetString() != current[i].Rule.Quantity ||
                signed.GetProperty("authorizedRanges")[0].GetProperty("from").GetString() != current[i].Rule.Route.DemandFrom ||
                original.Request.Product != l.Product || original.Identity != current[i].Rule.Identity
                || original.Request.SourceSiteRef != l.SourceSiteRef
                || original.Request.DestinationSiteRef != l.DestinationSiteRef || original.TransitSiteRef != current[i].Transit
                || original.Request.BaseQuantity != l.BaseQuantity || !original.StockRows.SequenceEqual(current[i].Rule.StockRows))
                throw Error("TRANSFER_SOURCE_CHANGED", 412);
        }
    }

    private static async Task<TransferManagedViewV1> CloseManagedBudget(TransferManagedViewV1 view,
        TransferDemandBudgetV1 budget, CancellationToken ct)
    {
        var lines = new List<TransferManagedLineV1>();
        foreach (var current in view.Lines)
        {
            var line = current.Request;
            var done = view.Stages.Where(s => s.State == "COMPLETED").SelectMany(s => s.Lines)
                .Where(p => p.Selection.RequestLineId == line.Id).OrderBy(p => N(p.DemandFrom)).ToArray();
            var total = done.Sum(p => N(p.Selection.Quantity));
            if (total < N(line.BaseQuantity))
            {
                await budget.Release(line.BudgetKey, line.BindingId, view.Id, line.Id, ct);
                if (done.Length != 0)
                {
                    // 原绑定不可改。预算锁内按已完成段重绑，紧凑的绑定坐标不改写原阶段的三组区间。
                    var offset = 0m;
                    var segments = done.Select(piece =>
                    {
                        var start = offset;
                        offset += N(piece.Selection.Quantity);
                        return new TransferDemandBudgetV1.Segment(piece.SegmentId.ToString("D"),
                            new(Q(start), Q(offset)), new(piece.DemandFrom, piece.DemandTo));
                    }).ToArray();
                    var next = Guid.NewGuid();
                    // 旧审批可能先完成部分移动，再发生来源换版。仅用现版重绑已完成段。
                    var currentDemand = await budget.CurrentLocal(line.BudgetKey, ct);
                    var d = currentDemand.Ref;
                    var result = await budget.Bind(line.BudgetKey, new(next, view.Id, line.Id,
                        d, Q(total), segments), ct);
                    line = line with { BindingId = next, BindingOriginalJson = result,
                        DemandRef = new(d.Owner, d.Id, d.Version, d.Digest), DemandOriginalJson = currentDemand.Body };
                }
            }
            lines.Add(current with { Request = line });
        }
        return view with { Lines = [.. lines] };
    }
}
